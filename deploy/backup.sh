#!/usr/bin/env bash
# Respaldo de la base de STR con pg_dump, en formato custom (se restaura con pg_restore). Lo corre str-backup.timer.
# La conexión sale de las variables de libpq (PGHOST, PGUSER, PGDATABASE...); por defecto, la base local "str" por
# socket. pg_dump tiene que ser de la misma versión mayor que el servidor o más nueva.
set -euo pipefail

dir="${STR_BACKUP_DIR:-/var/backups/str}"
keep_days="${STR_BACKUP_KEEP_DAYS:-30}"
export PGDATABASE="${PGDATABASE:-str}"

mkdir -p "$dir"
stamp="$(date +%Y%m%d-%H%M%S)"
partial="$dir/.str-$stamp.dump.partial"
final="$dir/str-$stamp.dump"

# Se escribe aparte y se renombra al final: un respaldo a medias nunca queda con nombre de respaldo, y si algo falla
# se borra.
trap 'rm -f "$partial"' EXIT
pg_dump --format=custom --file="$partial"
pg_restore --list "$partial" > /dev/null
mv "$partial" "$final"

# Solo borra respaldos de este script más viejos que keep_days. Los datos de STR no se tocan.
find "$dir" -maxdepth 1 -type f -name 'str-*.dump' -mtime +"$keep_days" -delete

echo "Respaldo listo: $final ($(du -h "$final" | cut -f1))"
