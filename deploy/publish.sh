#!/usr/bin/env bash
# Arma lo que se copia al servidor de planta: la API autocontenida (no necesita .NET instalado), el dashboard
# compilado, el script idempotente de migraciones y los archivos de deploy/. Se corre desde la raíz del repositorio,
# en el commit que se va a desplegar. Uso: deploy/publish.sh [carpeta de salida]
set -euo pipefail

out="${1:-out/str}"
# PROVISIONAL: la arquitectura del servidor de planta está por confirmar.
runtime="${STR_RUNTIME:-linux-x64}"

case "$out" in
  "" | "/" | "." | "..") echo "Carpeta de salida no válida: '$out'" >&2; exit 1 ;;
esac
if [ ! -f Str.slnx ]; then
  echo "Corre este script desde la raíz del repositorio." >&2
  exit 1
fi

rm -rf "$out"
mkdir -p "$out"

dotnet publish src/Str.Api -c Release -r "$runtime" --self-contained -o "$out/api"
# Herramientas de compilación que llegan por EF Core Design (lo usa dotnet ef, no la API): no van a planta.
rm -rf "$out/api"/BuildHost-*
(cd web && npm ci && npm run build)
cp -r web/dist "$out/web"
dotnet tool restore
dotnet ef migrations script --idempotent --project src/Str.Infrastructure -o "$out/migraciones.sql"
mkdir -p "$out/deploy"
cp deploy/backup.sh deploy/update.sh deploy/certificados.sh deploy/admin.sh deploy/str.env.example "$out/deploy/"
cp -r deploy/systemd "$out/deploy/"
# El servidor de pruebas de Windows (docs/instalacion-windows-pruebas.md). Sin el .env de una prueba local, si lo hay.
cp -r deploy/windows "$out/deploy/"
rm -f "$out/deploy/windows/.env"
git rev-parse HEAD > "$out/VERSION"

echo "Listo en $out (commit $(cat "$out/VERSION"))."
