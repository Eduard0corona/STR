#!/usr/bin/env bash
# Certificados HTTPS de STR con una autoridad propia de la planta (ADR 0021, docs/despliegue.md).
#
# Uso, como root en el servidor de STR:
#   sudo deploy/certificados.sh autoridad             crea la autoridad de la planta (una sola vez)
#   sudo deploy/certificados.sh autoridad --reemplazar crea otra; hay que reinstalarla en todos los dispositivos
#   sudo deploy/certificados.sh servidor <ip> [nombre] emite el certificado del servidor para su IP (y su nombre)
#
# La autoridad (ca.crt) se instala una vez en cada PC, tablet y teléfono que abra el dashboard; así el navegador confía
# en el certificado del servidor sin advertencias. Su llave (ca.key) firma certificados: quien la tenga puede hacerse
# pasar por STR. Después de emitir el del servidor, sácala a un medio externo guardado y bórrala del servidor.
set -Eeuo pipefail

ca_dir="${STR_CA_DIR:-/etc/str/ca}"
tls_dir="${STR_TLS_DIR:-/etc/str/tls}"
grupo="${STR_GROUP:-str}"
# 10 años la autoridad: reemplazarla obliga a reinstalarla en cada dispositivo. 2 años el del servidor; la vista
# Técnico avisa 30 días antes de que venza.
dias_autoridad=3650
dias_servidor=730

# Carpeta temporal de la llave y la solicitud del servidor: se borra al salir, aunque algo falle.
tmp=""
trap 'if [ -n "$tmp" ]; then rm -rf "$tmp"; fi' EXIT

falla() { echo "ERROR: $*" >&2; exit 1; }
# Un paso que falla sin su propio mensaje (openssl, disco lleno) no puede terminar en silencio.
trap 'echo "ERROR: falló el paso de la línea $LINENO (código $?). No se cambió el certificado en uso." >&2' ERR
uso() {
  sed -n '4,7p' "$0" | sed 's/^# \{0,1\}//' >&2
  exit 2
}

[ "$(id -u)" -eq 0 ] || falla "Córrelo con sudo."
command -v openssl > /dev/null || falla "Falta openssl (sudo apt install openssl)."
[ $# -ge 1 ] || uso

autoridad() {
  local reemplazar=0
  [ "${1:-}" = "--reemplazar" ] && reemplazar=1
  if [ -e "$ca_dir/ca.crt" ] && [ "$reemplazar" -eq 0 ]; then
    falla "Ya hay una autoridad en $ca_dir. Reemplazarla obliga a reinstalarla en todos los dispositivos; si de veras \
quieres hacerlo, usa «autoridad --reemplazar»."
  fi
  # 755: ca.crt es público y se copia a cada dispositivo; la llave queda en 600 por el umask de abajo.
  install -d -o root -g root -m 755 "$ca_dir"
  (
    umask 077
    openssl req -x509 -new -newkey rsa:4096 -nodes -sha256 -days "$dias_autoridad" \
      -keyout "$ca_dir/ca.key" -out "$ca_dir/ca.crt" \
      -subj "/O=STR/CN=STR autoridad de la planta" \
      -addext "basicConstraints=critical,CA:TRUE,pathlen:0" \
      -addext "keyUsage=critical,keyCertSign,cRLSign" 2> "$ca_dir/.openssl.log" \
      || { cat "$ca_dir/.openssl.log" >&2; rm -f "$ca_dir/.openssl.log"; falla "openssl no pudo crear la autoridad."; }
    rm -f "$ca_dir/.openssl.log"
  )
  chmod 644 "$ca_dir/ca.crt"
  echo "Autoridad creada en $ca_dir (vence en $dias_autoridad días)."
  echo "Siguiente paso: sudo $0 servidor <ip-del-servidor> [nombre]"
  echo "Instala $ca_dir/ca.crt en cada dispositivo que abra el dashboard (docs/despliegue.md, sección 2)."
}

servidor() {
  local ip="${1:-}" nombre="${2:-}"
  [ -n "$ip" ] || uso
  local octeto
  [[ "$ip" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}$ ]] || falla "«$ip» no es una dirección IPv4."
  for octeto in ${ip//./ }; do
    # Sin ceros a la izquierda: «010» unos lo leen como 10 y otros como octal.
    { [ "$((10#$octeto))" -le 255 ] && ! [[ "$octeto" =~ ^0[0-9] ]]; } || falla "«$ip» no es una dirección IPv4."
  done
  if [ -n "$nombre" ] && ! [[ "$nombre" =~ ^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$ ]]; then
    falla "«$nombre» no es un nombre de host válido."
  fi
  [ -f "$ca_dir/ca.crt" ] || falla "No hay autoridad en $ca_dir. Créala con: sudo $0 autoridad"
  [ -f "$ca_dir/ca.key" ] || falla "Falta la llave de la autoridad ($ca_dir/ca.key). Cópiala desde el medio externo \
donde se guardó, emite el certificado y vuelve a sacarla."
  getent group "$grupo" > /dev/null || falla "No existe el grupo $grupo (docs/despliegue.md, sección 2)."

  local san="IP:$ip"
  [ -n "$nombre" ] && san="$san,DNS:$nombre"
  tmp="$(mktemp -d)"
  (
    umask 077
    openssl req -new -newkey rsa:2048 -nodes -keyout "$tmp/str.key" -out "$tmp/str.csr" \
      -subj "/O=STR/CN=${nombre:-$ip}" 2> "$tmp/openssl.log" \
      || { cat "$tmp/openssl.log" >&2; falla "openssl no pudo crear la llave del servidor."; }
    printf '%s\n' "subjectAltName=$san" "basicConstraints=critical,CA:FALSE" \
      "keyUsage=critical,digitalSignature,keyEncipherment" "extendedKeyUsage=serverAuth" > "$tmp/ext.cnf"
    openssl x509 -req -in "$tmp/str.csr" -CA "$ca_dir/ca.crt" -CAkey "$ca_dir/ca.key" -CAcreateserial \
      -CAserial "$ca_dir/ca.srl" -days "$dias_servidor" -sha256 -extfile "$tmp/ext.cnf" -out "$tmp/str.crt" 2> "$tmp/openssl.log" \
      || { cat "$tmp/openssl.log" >&2; falla "openssl no pudo firmar el certificado del servidor."; }
  )
  openssl verify -CAfile "$ca_dir/ca.crt" "$tmp/str.crt" > /dev/null || falla "El certificado emitido no verifica."

  install -d -o root -g "$grupo" -m 750 "$tls_dir"
  # Primero con nombre temporal y luego los dos juntos: un certificado nuevo con la llave vieja no arrancaría.
  install -o root -g "$grupo" -m 640 "$tmp/str.crt" "$tls_dir/.str.crt.nuevo"
  install -o root -g "$grupo" -m 640 "$tmp/str.key" "$tls_dir/.str.key.nuevo"
  mv -f "$tls_dir/.str.key.nuevo" "$tls_dir/str.key"
  mv -f "$tls_dir/.str.crt.nuevo" "$tls_dir/str.crt"
  echo "Certificado del servidor en $tls_dir/str.crt, para $san (vence en $dias_servidor días)."
  echo "Para que STR lo use: sudo systemctl restart str-api"
  echo
  echo "AVISO: la llave de la autoridad sigue en $ca_dir/ca.key. Cópiala a un medio externo guardado y bórrala del"
  echo "servidor:  sudo shred -u $ca_dir/ca.key"
  echo "Se necesita otra vez para renovar el certificado (cada 2 años) o si cambia la IP del servidor."
}

accion="$1"
shift
case "$accion" in
  autoridad) autoridad "$@" ;;
  servidor) servidor "$@" ;;
  *) uso ;;
esac
