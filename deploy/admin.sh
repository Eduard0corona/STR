#!/usr/bin/env bash
# Crea un administrador de STR o le pone contraseña nueva (diseño de seguridad; docs/despliegue.md, sección 3).
# Uso, como root en el servidor de STR:
#   sudo /opt/str/deploy/admin.sh crear <usuario> [nombre visible]
#   sudo /opt/str/deploy/admin.sh restablecer <usuario>
# La contraseña se pide sin mostrarla; nunca va como argumento.
set -Eeuo pipefail

etc="${STR_ETC:-/etc/str}"
api="${STR_API:-/opt/str/api/Str.Api}"

[ "$(id -u)" -eq 0 ] || { echo "Córrelo con sudo." >&2; exit 1; }
[ $# -ge 2 ] || { sed -n '3,6p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
[ -r "$etc/str.env" ] || { echo "No se puede leer $etc/str.env." >&2; exit 1; }
[ -x "$api" ] || { echo "No está la API en $api." >&2; exit 1; }

# str.env no es un script: la cadena de conexión lleva «;» y un «source» la partiría. Se exporta línea por línea.
while IFS= read -r linea || [ -n "$linea" ]; do
  [[ "$linea" =~ ^([A-Za-z_][A-Za-z0-9_]*)=(.*)$ ]] || continue
  nombre="${BASH_REMATCH[1]}" valor="${BASH_REMATCH[2]}"
  # systemd acepta el valor entre comillas y se las quita; aquí también.
  if [[ "$valor" =~ ^\"(.*)\"$ || "$valor" =~ ^\'(.*)\'$ ]]; then valor="${BASH_REMATCH[1]}"; fi
  export "$nombre=$valor"
done < "$etc/str.env"

exec "$api" admin "$@"
