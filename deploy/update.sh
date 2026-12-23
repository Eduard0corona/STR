#!/usr/bin/env bash
# Actualiza STR en el servidor de planta con el paquete que arma deploy/publish.sh. Antes de detener STR comprueba
# todo lo que puede (el paquete, la instalación, la base y las claves nuevas de str.env) y pide confirmación. Luego
# respalda la base, detiene STR, aplica las migraciones, cambia los archivos, arranca y comprueba que responda con la
# versión nueva. Se detiene al primer error y dice cómo seguir. La versión anterior queda en /opt/str/anterior.
# Lo que hace cada paso, y cómo hacerlo a mano: docs/despliegue.md, sección 4.
#
# Uso, desde la carpeta del paquete (la que tiene api/, web/, deploy/, migraciones.sql y VERSION):
#   sudo deploy/update.sh             actualiza; pide la contraseña de la base y confirmación
#   sudo deploy/update.sh --si        sin pedir confirmación
#   sudo /opt/str/deploy/update.sh --volver
#                                     regresa a la versión anterior (/opt/str/anterior)
# La contraseña del rol str de PostgreSQL se pide una vez, o se toma de PGPASSWORD. Nunca se escribe en el log.
set -Eeuo pipefail

opt="${STR_OPT:-/opt/str}"
etc="${STR_ETC:-/etc/str}"
units="${STR_UNITS:-/etc/systemd/system}"
url="${STR_URL:-http://localhost:5080}"
log_dir="${STR_LOG_DIR:-/var/log}"
espera="${STR_WAIT_SECONDS:-90}"
export PGHOST="${PGHOST:-localhost}" PGUSER="${PGUSER:-str}" PGDATABASE="${PGDATABASE:-str}"

modo="actualizar"
confirmar=1
for arg in "$@"; do
  case "$arg" in
    --volver) modo="volver" ;;
    --si) confirmar=0 ;;
    *) echo "Opción desconocida: $arg (usa --volver o --si)" >&2; exit 2 ;;
  esac
done

script="$(readlink -f "${BASH_SOURCE[0]}")"
# Con --volver el script suele correr desde /opt/str/deploy, que se mueve a mitad del camino: corre una copia.
case "$script" in
  "$opt"/*)
    if [ -z "${STR_UPDATE_COPIA:-}" ]; then
      copia="$(mktemp /tmp/str-update-XXXXXX.sh)"
      cp "$script" "$copia"
      STR_UPDATE_COPIA="$script" exec bash "$copia" "$@"
    fi
    ;;
esac
paquete="$(cd "$(dirname "${STR_UPDATE_COPIA:-$script}")/.." && pwd)"

etapa="comprobaciones"
# Qué hacer según hasta dónde llegó. Va con cada error, con mensaje propio o sin él.
que_hacer() {
  case "$etapa" in
    comprobaciones | respaldo)
      echo "No se cambió nada: STR sigue corriendo con la versión que tenía."
      return ;;
    migraciones)
      echo "STR está detenido, con los archivos de la versión de antes. Revisa el error de arriba y arráncala con"
      echo "  sudo systemctl start str-api"
      echo "Las migraciones que alcanzaron a aplicarse se quedan en la base." ;;
    archivos | arranque | comprobacion)
      echo "Para regresar a la versión de antes:"
      echo "  sudo $opt/deploy/update.sh --volver"
      echo "(si $opt/deploy quedó incompleto: sudo $paquete/deploy/update.sh --volver)" ;;
    volver-detenido)
      echo "No se cambió ningún archivo en $opt: sigue la versión instalada. Si STR no está corriendo, arráncalo con"
      echo "  sudo systemctl start str-api" ;;
    volver)
      echo "La vuelta no terminó. Revisa qué hay en $opt y en $opt/anterior antes de seguir (docs/despliegue.md)." ;;
  esac
  echo "Log del servicio: journalctl -u str-api -n 50"
}
falla() {
  echo
  echo "ERROR: $*" >&2
  que_hacer >&2
  exit 1
}
al_fallar() {
  echo
  echo "ERROR en la línea $2 (código $1), en la etapa «$etapa»." >&2
  que_hacer >&2
}
trap 'al_fallar $? $LINENO' ERR

paso() { echo; echo "== $(date '+%H:%M:%S') $*"; }

[ "$(id -u)" -eq 0 ] || falla "Córrelo con sudo."
mkdir -p "$log_dir"
log="$log_dir/str-actualizacion-$(date +%Y%m%d-%H%M%S).log"
exec > >(tee -a "$log") 2>&1
echo "STR: $modo, $(date '+%Y-%m-%d %H:%M:%S %z'). Log: $log"

pedir_contrasena() {
  if [ -z "${PGPASSWORD:-}" ]; then
    read -r -s -p "Contraseña del rol $PGUSER de PostgreSQL: " PGPASSWORD
    echo
    export PGPASSWORD
  fi
  psql -X -q -t -A -c "SELECT 1" > /dev/null \
    || falla "No se pudo entrar a la base $PGDATABASE en $PGHOST como $PGUSER."
}

preguntar() {
  local respuesta
  read -r -p "$1 [s/N] " respuesta
  case "$respuesta" in
    s | S | si | sí | Si | Sí) return 0 ;;
    *) return 1 ;;
  esac
}

confirmar_o_salir() {
  [ "$confirmar" -eq 1 ] || return 0
  preguntar "$1" || { echo "Cancelado. No se cambió nada."; exit 0; }
}

# Espera a que STR responda, que alcance la base y que corra la versión esperada.
comprobar() {
  local esperada=$1 inicio=$SECONDS
  until curl -fsS -o /dev/null "$url/health" 2> /dev/null; do
    if [ $((SECONDS - inicio)) -ge "$espera" ]; then
      systemctl --no-pager status str-api | head -20 || true
      falla "STR no responde en $url/health después de $espera s."
    fi
    sleep 2
  done
  echo "Responde en $url/health."
  # Primero la respuesta completa: con pipefail, «curl | grep -q» falla si grep cierra antes de que curl termine.
  local listo estado
  if listo="$(curl -fsS "$url/health/ready" 2> /dev/null)"; then
    # Desde la versión con usuarios, /api pide sesión; /health/ready dice sin ella, solo a localhost, si alcanza la
    # base y qué versión corre.
    grep -q '"database":"ok"' <<< "$listo" \
      || falla "STR arrancó pero no alcanza la base (lo dice $url/health/ready)."
    echo "Alcanza la base."
    grep -q "$esperada" <<< "$listo" \
      || falla "STR responde, pero no con la versión $esperada (lo dice /health/ready). ¿Arrancó la que no era?"
  else
    # Una versión de antes de los usuarios (al volver con --volver) no tiene /health/ready, y su /api no pide sesión.
    # /health no consulta la base; /api/overview sí.
    # /health/ready solo responde a localhost: con STR_URL apuntando a otra dirección no se puede comprobar así.
    curl -fsS -o /dev/null "$url/api/overview" \
      || falla "STR arrancó pero no alcanza la base: $url/api/overview no respondió 200. Si STR_URL no es localhost, quítala: desde la versión con usuarios, la comprobación usa /health/ready, que solo responde en el mismo servidor."
    echo "Alcanza la base."
    estado="$(curl -fsS "$url/api/status")" || falla "STR no respondió $url/api/status."
    grep -q "$esperada" <<< "$estado" \
      || falla "STR responde, pero no con la versión $esperada (lo dice /api/status). ¿Arrancó la que no era?"
  fi
  echo "Corre la versión $esperada."
}

# Lo que quede sin procesar en el inbox lo procesará la versión anterior. Si no conoce su tipo (por ejemplo, las
# lecturas del contrato v1 al volver a una versión de antes de ese contrato), lo reintenta MaxAttempts (10) veces,
# detiene la cola mientras tanto y lo abandona, y un mensaje abandonado no se reprocesa. --volver lo revisa antes de
# detener STR y otra vez ya detenido: lo que entre en medio, o lo que el apagado deje a medias, solo se ve entonces.
# Devuelve 0 si no queda nada, 1 si queda algo y 2 si no se pudo revisar.
revisar_inbox() {
  local pendientes
  # -w: sin contraseña, psql falla en vez de preguntarla.
  if ! pendientes="$(psql -X -q -w -t -A -F ' ' -c "SELECT source, event_type, count(*) FROM inbox_messages
      WHERE processed_at IS NULL AND attempts < 10 GROUP BY 1, 2 ORDER BY 1, 2")"; then
    echo "AVISO: no se pudo revisar el inbox en la base $PGDATABASE ($PGHOST, rol $PGUSER)."
    return 2
  fi
  [ -n "$pendientes" ] || { echo "El inbox no tiene mensajes sin procesar."; return 0; }
  echo "AVISO: el inbox tiene mensajes sin procesar (origen, tipo y cuántos):"
  while IFS= read -r linea; do echo "  $linea"; done <<< "$pendientes"
  echo "  Los va a procesar la versión anterior. Si no conoce alguno de esos tipos, lo abandona tras 10 intentos y se"
  echo "  pierde. Lo más seguro es volver con la línea detenida y el inbox vacío (docs/despliegue.md, sección 4)."
  return 1
}

# Si con STR ya detenido queda algo en el inbox y no se regresa, la versión instalada vuelve a correr como estaba.
arrancar_instalada() {
  paso "Arrancando otra vez la versión instalada, sin cambiar nada"
  systemctl reset-failed str-api 2> /dev/null || true
  systemctl start str-api
  if [ "$actual" != desconocida ]; then comprobar "$actual"; fi
  etapa="comprobaciones"
}

# Si str.env pide escuchar en un puerto menor a 1024 (por ejemplo HTTPS en el 443), que solo se abre con
# CAP_NET_BIND_SERVICE. Una URL https sin puerto es el 443.
puerto_privilegiado() {
  local url puerto
  while IFS= read -r url; do
    if [[ "$url" =~ ^https?://[^/]*:([0-9]+) ]]; then
      puerto="${BASH_REMATCH[1]}"
    elif [[ "$url" =~ ^https:// ]]; then
      puerto=443
    else
      puerto=80
    fi
    [ "$((10#$puerto))" -lt 1024 ] && return 0
  done < <(grep -E '^(Urls|Kestrel__Endpoints__[A-Za-z0-9_]+__Url)=' "$1" 2> /dev/null | cut -d= -f2- | tr ';' '\n')
  return 1
}

copiar_unidades() {
  cp "$opt/deploy/systemd/str-api.service" "$opt/deploy/systemd/str-backup.service" \
    "$opt/deploy/systemd/str-backup.timer" "$units/"
  systemctl daemon-reload
}

if [ "$modo" = "volver" ]; then
  if [ ! -x "$opt/anterior/api/Str.Api" ] || [ ! -f "$opt/anterior/VERSION" ]; then
    falla "No hay una versión anterior completa en $opt/anterior."
  fi
  actual="$(cat "$opt/VERSION" 2> /dev/null || echo desconocida)"
  anterior="$(cat "$opt/anterior/VERSION")"
  # Las versiones de antes de HTTPS (ADR 0021) traen una unidad sin CAP_NET_BIND_SERVICE: con str.env escuchando en
  # el 443, la anterior no podría abrirlo y STR se quedaría sin arrancar justo al volver. Se detiene antes de tocar nada.
  if puerto_privilegiado "$etc/str.env" \
    && ! grep -q "CAP_NET_BIND_SERVICE" "$opt/anterior/deploy/systemd/str-api.service" 2> /dev/null; then
    falla "La versión anterior no puede escuchar en un puerto menor a 1024, y $etc/str.env lo pide (HTTPS en el 443). \
Antes de volver, cambia en $etc/str.env las líneas Kestrel__Endpoints__... por Urls=http://0.0.0.0:5080 y vuelve a \
correr esto (docs/despliegue.md, sección 4)."
  fi
  echo "Instalada: $actual"
  echo "Anterior:  $anterior"
  echo "La base se queda como está: las migraciones de la versión instalada no se deshacen. Si la anterior no"
  echo "arranca por ellas, hay que restaurar el respaldo de antes de actualizar (docs/despliegue.md, «Respaldos»)."
  if [ -z "${PGPASSWORD:-}" ] && [ "$confirmar" -eq 1 ]; then
    read -r -s -p "Contraseña del rol $PGUSER de PostgreSQL (para revisar el inbox): " PGPASSWORD
    echo
    export PGPASSWORD
  fi
  inbox=0
  revisar_inbox || inbox=$?
  if [ "$confirmar" -eq 0 ]; then
    [ "$inbox" -ne 1 ] \
      || falla "Con --si no se vuelve mientras haya mensajes sin procesar. Revísalos o córrelo sin --si."
    [ "$inbox" -ne 2 ] \
      || falla "Con --si no se vuelve sin revisar el inbox. Da la contraseña en PGPASSWORD o córrelo sin --si."
  fi
  confirmar_o_salir "¿Regresar a la versión anterior? STR se detiene mientras tanto."

  etapa="volver-detenido"
  paso "Deteniendo STR"
  systemctl stop str-api
  paso "Revisando el inbox otra vez, con STR detenido"
  inbox=0
  revisar_inbox || inbox=$?
  if [ "$inbox" -ne 0 ]; then
    if [ "$confirmar" -eq 0 ] \
      || ! preguntar "¿Regresar de todos modos? Si no, vuelve a arrancar la versión instalada."; then
      arrancar_instalada
      falla "No se regresó: con STR detenido, el inbox no quedó vacío o no se pudo revisar." \
        "Vuelve a intentarlo con la línea detenida."
    fi
  fi

  etapa="volver"
  paso "Cambiando los archivos"
  rm -rf "$opt/descartada"
  mkdir -p "$opt/descartada"
  for x in api web deploy VERSION; do
    if [ -e "$opt/$x" ]; then mv "$opt/$x" "$opt/descartada/"; fi
  done
  for x in api web deploy VERSION; do
    if [ -e "$opt/anterior/$x" ]; then mv "$opt/anterior/$x" "$opt/"; fi
  done
  rmdir "$opt/anterior"
  copiar_unidades
  paso "Arrancando STR"
  systemctl reset-failed str-api 2> /dev/null || true
  systemctl start str-api
  comprobar "$anterior"
  paso "Listo: STR corre otra vez la versión $anterior. La que se descartó quedó en $opt/descartada."
  exit 0
fi

paso "Comprobando el paquete y la instalación"
[ "$paquete" != "$opt" ] || falla "Para actualizar, corre el update.sh del paquete nuevo, no el de $opt."
for f in api/Str.Api web/index.html migraciones.sql VERSION deploy/backup.sh deploy/update.sh deploy/certificados.sh deploy/admin.sh deploy/str.env.example \
  deploy/systemd/str-api.service deploy/systemd/str-backup.service deploy/systemd/str-backup.timer; do
  [ -e "$paquete/$f" ] || falla "Al paquete $paquete le falta $f. Ármalo con deploy/publish.sh."
done
# VERSION se copia al final. Si $opt no lo tiene y anterior sí, una corrida se cortó copiando los archivos (sesión
# caída, disco lleno): lo de $opt está a medias y anterior es la única copia buena de la versión de antes.
incompleta=0
if [ ! -f "$opt/VERSION" ] && [ -f "$opt/anterior/VERSION" ]; then incompleta=1; fi
if [ ! -f "$etc/str.env" ] || { [ ! -x "$opt/api/Str.Api" ] && [ "$incompleta" -eq 0 ]; }; then
  falla "No hay una instalación en $opt con $etc/str.env. Para la primera, sigue la sección 3 de docs/despliegue.md."
fi
nueva="$(cat "$paquete/VERSION")"
actual="$(cat "$opt/VERSION" 2> /dev/null || echo desconocida)"
# anterior no se rota si lo instalado es esta misma versión (por ejemplo, tras corregir str.env después de una
# comprobación fallida) ni si la instalación quedó a medias: si se rotara, se perdería la única copia de la de antes.
conservar_anterior=0
if [ "$actual" = "$nueva" ] || [ "$incompleta" -eq 1 ]; then conservar_anterior=1; fi

# Claves que la plantilla trae activas y str.env no. Solo los nombres: los valores pueden ser secretos. Los elementos
# de una lista (…__0, …__1) no cuentan, porque cada planta tiene los suyos.
claves() { grep -E '^[A-Za-z_][A-Za-z0-9_]*=' "$1" | cut -d= -f1 | grep -Ev '__[0-9]+$' | sort -u || true; }
faltan="$(comm -23 <(claves "$paquete/deploy/str.env.example") <(claves "$etc/str.env") | paste -sd' ' -)"

# Espacio para la copia nueva, con margen.
necesita=$(( $(du -sk "$paquete" | cut -f1) * 2 ))
libre=$(df --output=avail -k "$opt" | tail -1 | tr -d ' ')
[ "$libre" -gt "$necesita" ] || falla "Falta espacio en $opt: hay ${libre} KB libres y hacen falta unos ${necesita} KB."

pedir_contrasena
# Las migraciones de la versión nueva que la base todavía no tiene. El script es idempotente: aplica solo esas.
aplicadas="$(psql -X -q -t -A -c 'SELECT "MigrationId" FROM "__EFMigrationsHistory"' 2> /dev/null || true)"
pendientes="$(grep -oE "\"MigrationId\" = '[^']+'" "$paquete/migraciones.sql" | cut -d"'" -f2 | sort -u \
  | comm -23 - <(echo "$aplicadas" | sort -u) | paste -sd' ' -)"

echo "Instalada: $actual"
echo "Nueva:     $nueva"
echo "Migraciones nuevas: ${pendientes:-ninguna}"
if [ -n "$faltan" ]; then
  echo "AVISO: la plantilla trae claves que $etc/str.env no tiene: $faltan"
  echo "       Revisa en docs/despliegue.md, sección 4, si hay que agregarlas antes de seguir."
fi
echo "Si esta versión cambia una línea que ya existe en str.env, va en la sección 4 de docs/despliegue.md: revísala."
if [ "$incompleta" -eq 1 ]; then
  echo "AVISO: $opt no tiene VERSION: parece una actualización que se cortó copiando los archivos. Se reemplaza lo"
  echo "       que haya y $opt/anterior ($(cat "$opt/anterior/VERSION")) se queda como está."
elif [ "$actual" = "$nueva" ]; then
  echo "AVISO: esa versión ya está instalada. Se vuelve a copiar y $opt/anterior se queda como está."
fi
confirmar_o_salir "¿Actualizar? STR se detiene unos minutos."

etapa="respaldo"
paso "Respaldando la base (str-backup.service)"
systemctl start str-backup.service \
  || falla "El respaldo falló (journalctl -u str-backup)."

etapa="migraciones"
paso "Deteniendo STR"
systemctl stop str-api
paso "Aplicando las migraciones"
psql -X -q -v ON_ERROR_STOP=1 -f "$paquete/migraciones.sql"

etapa="archivos"
if [ "$conservar_anterior" -eq 1 ]; then
  paso "Cambiando los archivos ($opt/anterior no se toca)"
  for x in api web deploy VERSION; do rm -rf "${opt:?}/$x"; done
else
  paso "Cambiando los archivos (la versión de antes queda en $opt/anterior)"
  rm -rf "$opt/anterior"
  mkdir -p "$opt/anterior"
  for x in api web deploy VERSION; do
    if [ -e "$opt/$x" ]; then mv "$opt/$x" "$opt/anterior/"; fi
  done
fi
cp -r "$paquete/api" "$paquete/web" "$paquete/deploy" "$opt/"
# Al final, para que su falta marque una copia que no terminó.
cp "$paquete/VERSION" "$opt/"
copiar_unidades

etapa="arranque"
paso "Arrancando STR"
systemctl reset-failed str-api 2> /dev/null || true
systemctl start str-api

etapa="comprobacion"
comprobar "$nueva"

paso "Listo: STR pasó de $actual a $nueva."
if [ -f "$opt/anterior/VERSION" ]; then
  echo "La versión $(cat "$opt/anterior/VERSION") quedó en $opt/anterior."
  echo "Para regresar: sudo $opt/deploy/update.sh --volver"
fi
echo "Abre la vista Técnico y revisa la salud de las conexiones."
