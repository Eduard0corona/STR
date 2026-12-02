# 0009. Migraciones de EF Core, aplicadas antes de desplegar

**Estado:** aceptada (1 de diciembre de 2026)

## Contexto
El esquema se creaba con `EnsureCreated`, que no sabe cambiar una base que ya existe. En planta la base guarda la
trazabilidad de la temporada: no se puede borrar para cambiar el esquema.

## Decisión
- El esquema vive en migraciones de EF Core, en `Str.Infrastructure`. La versión de `dotnet ef` está fijada en
  `dotnet-tools.json`.
- En desarrollo, la API aplica las migraciones al arrancar.
- Fuera de desarrollo, la API no cambia el esquema. Las migraciones se aplican antes de desplegar, con respaldo previo,
  mediante un script SQL idempotente que se revisa antes de correrlo. Si no hay `psql`, con un bundle autocontenido.
- Fuera de desarrollo, la API comprueba al arrancar que la base tenga todas las migraciones, y si falta alguna
  no arranca. Si no puede consultar la base (no responde o rechaza las credenciales), arranca igual y registra la
  causa, como antes de esta comprobación: qué hacer con la línea cuando STR o la base caen sigue abierto con la planta.
- Una fábrica de tiempo de diseño crea el contexto para `dotnet ef` sin arrancar la API, así las herramientas no
  dependen de la configuración del Sizer ni del resto de la composición.
- Las pruebas construyen su base con las migraciones, y una prueba falla si el modelo cambió sin su migración.

## Consecuencias
- Desplegar una versión que cambia el esquema tiene un paso previo y visible, que se puede revisar y respaldar.
- Si se despliega la API sin aplicar las migraciones, no arranca y dice cuáles faltan, en vez de dejar a sus workers
  fallando en ciclo contra tablas o columnas que no existen.
- Las bases de desarrollo creadas con `EnsureCreated` se borran una vez.
- `Microsoft.EntityFrameworkCore.Design` trae por MSBuild dos paquetes con vulnerabilidades conocidas. Se fijan
  versiones corregidas en `Str.Infrastructure` hasta que EF Core suba las suyas.
