# Recorrido de la guía de instalación en un contenedor limpio, 27 de diciembre de 2026

Se siguió [instalacion-planta.md](../instalacion-planta.md) de principio a fin, al pie de la letra, en un servidor sin
nada instalado, para ver si alcanza para dejar STR funcionando. Encontró un defecto que impedía arrancar STR en planta
(la migración `AddLotActivationOrder`) y cinco diferencias en la guía. Las seis quedaron corregidas.

## Entorno

| | |
|---|---|
| Código | `main` en `dded4ca` (con la guía del #44); después, la rama `ccr-ce55d452-recorrido-guia` en `2d802c4`, con la migración corregida |
| Servidor | Contenedor Docker con Ubuntu 24.04 y systemd como proceso 1 (`--privileged`). La imagen solo trae `systemd`, `dbus`, `sudo` y `ca-certificates`; `openssl` llega con `ca-certificates`. Nada de PostgreSQL, `curl`, `libicu` ni STR |
| Paquete | `deploy/publish.sh` en esta máquina, copiado al contenedor con `docker cp` en lugar de `scp` |
| Red de planta, Sizer y PLC | La máquina anfitriona (172.17.0.1). Sin Sizer ni PLC reales: el callback y el latido se mandaron con `curl`, y el 8001 del Sizer fue un servidor HTTP cualquiera |
| Navegador | Chromium (Playwright) desde la anfitriona, sin la autoridad instalada: el certificado se comprobó aparte con `curl --cacert` |

## Lo que se hizo y qué pasó

| Sección | Paso | Resultado |
|---|---|---|
| 2 | Reglas de `ufw` | **Falló:** `ufw: command not found`. La guía lo usaba antes de instalarlo en la sección 3. Corregido: el firewall pasó a la sección 3, después de los paquetes. |
| 3 | `timedatectl` | **Diferencia:** «NTP service: n/a», porque la imagen no trae `systemd-timesyncd`. La guía decía qué revisar, no cómo activarlo. Corregido: instala `systemd-timesyncd` y `timedatectl set-ntp true`. No se activó en el contenedor: privilegiado, podría mover el reloj de la anfitriona. |
| 3 | `apt install postgresql postgresql-client openssl curl ufw` | Bien: PostgreSQL 16.16 y `pg_dump` de la misma versión. **Diferencia:** la API necesita ICU (`libicu74`), que llegó como dependencia de PostgreSQL; con la base en otro servidor faltaría. Corregido: `libicu74` va en la lista. |
| 3 | PostgreSQL al instalarse | Quedó detenido. Es de la imagen de Docker: trae `/usr/sbin/policy-rc.d`, que impide arrancar servicios durante `apt`. En un servidor real arranca solo; se arrancó a mano. |
| 3 | `ufw` (ya instalado), usuario `str` y carpetas | Bien. `ufw enable` pide confirmación; la guía corregida lo dice. |
| 3 | Zona horaria y tope de journald | Bien. |
| 4 | Rol y base con `\password`; contraseña de `openssl rand -base64 24` (traía un `+`) | Bien. `listen_addresses` en `localhost` y `max_connections` en 100, como vienen. La contraseña con `+` funcionó en `str.env`. |
| 5 | Autoridad, certificado del servidor y sacar la llave | Bien. Quedan `ca.crt` y `ca.srl`, como dice la guía. |
| 6 | Migraciones con `migraciones.sql` | **Falló:** `query has no destination for result data` en `AddLotActivationOrder`, y STR no arrancaba: «A la base le faltan migraciones». Es un defecto del código, ver abajo. Con la migración corregida: bien, y una segunda corrida no cambia nada. |
| 6 | Archivos, unidades, `str.env` con la tabla de la guía y `systemctl enable --now` | Bien. `str.env` quedó con dueño `root:str` y permisos 640. |
| 7 | `admin.sh crear` | Bien. |
| 7 | Un supervisor con contraseña temporal | Bien: entra, se le pide cambiarla, ve Operación y Trazabilidad, y registra un lote. |
| 7 | Una pantalla con «Registrar este navegador» | Bien: solo ve su vista. |
| 8 | STR alcanza al 8001 con `/dev/tcp` | Bien. Sin nada escuchando, el comando falla sin el mensaje. |
| 8 | Prueba del callback desde la «PC del Sizer» | Bien: 200 con la clave, 401 con otra, la entrada «formato no reconocido» en «Eventos del Sizer» y la línea `Callback del Sizer recibido desde 172.17.0.1` en el log. Con `curl`, no con PowerShell. |
| 9 | Latido con `Plc__Stations` | Bien: 200 para `recepcion-1`; 400 para una estación que no está en la lista, que aparece en «Requests del PLC rechazados». |
| 10 | `/health` por HTTPS y HTTP, `/health/ready`, `VERSION` y el primer respaldo | Bien. **Diferencia:** `/health/ready` da la versión como `1.0.0+<commit>`, no solo el commit. Corregido en la guía y en `despliegue.md`. |
| 10 | Firewall desde la red | Bien: 443 y 5080 responden; por el 5080 lo que no es `/integrations` ni `/health` va a HTTPS (`307`); el 5432 no responde. |
| 10 | Dashboard | Bien: pide usuario, «Tiempo real: conectado», y en verde STR, la base, el PLC, «Respaldo» y «Certificado»; el Sizer en gris. **Diferencia:** el ERP también sale en gris hasta el primer envío; la guía no lo decía. Corregido. «Configuración» mostró la clave del callback «configurada», las dos estaciones y las salidas 4 y 5. |
| 12 | `/etc/str/backup.env` gana sobre la unidad | Bien: con `STR_BACKUP_DIR` ahí, el respaldo fue a esa carpeta. |
| 12 | Otra hora del respaldo con un archivo aparte | Bien: el cambio sigue después de volver a copiar `str-backup.timer`, como hace `update.sh`. |

## El defecto de la migración

`deploy/publish.sh` arma `migraciones.sql` con `dotnet ef migrations script --idempotent`, y eso corren la primera
instalación y `update.sh`. Ese script envuelve cada sentencia de una migración en un bloque PL/pgSQL
(`DO $EF$ … $EF$`), donde un `SELECT` suelto no es válido. `AddLotActivationOrder` (#42) rellenaba el orden de
activación y terminaba con `SELECT setval(...)`. En desarrollo y en las pruebas las migraciones se aplican con
`MigrateAsync`, sin ese envoltorio, así que nada lo detectó. En planta, la primera instalación y cualquier actualización a
una versión con el #42 se habrían detenido en las migraciones.

La corrección pone el `setval` con `PERFORM` dentro de su propio `DO $$ … $$`, que vale en los dos casos. Para que no
vuelva a pasar, `MigrationScriptTests` genera el script como `publish.sh` y comprueba dos casos:

- lo corre en una base vacía, dos veces;
- lo corre desde la migración anterior con lotes ya activados, y revisa que los numere y que la secuencia siga.

Las dos pruebas fallaban antes de la corrección.

## Lo que no se probó

- El servidor de planta, su red real con dos conexiones (M9) y su firewall.
- La sincronización de la hora con NTP.
- El Sizer y el PLC reales. La prueba del callback con PowerShell desde Windows se hizo con `curl`.
- Instalar la autoridad en Windows, Android e iPad o iPhone.
- `update.sh` sobre esta instalación: se probó por separado con systemd real ([despliegue.md](../despliegue.md),
  sección 4), antes del #42.
