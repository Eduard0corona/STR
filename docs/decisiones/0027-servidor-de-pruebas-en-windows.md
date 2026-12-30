# 0027. Servidor de pruebas de la planta en Windows, con PostgreSQL en Docker Desktop

Fecha: 29 de diciembre de 2026. Estado: aceptada.

## Contexto

El servidor de pruebas que la planta tiene hoy es Windows 11 (confirmado por el usuario el 29 de diciembre de 2026), y la base se va a montar con Docker y PostgreSQL. La guía de
instalación ([instalacion-planta.md](../instalacion-planta.md)) supone Linux con systemd: el servicio, la
configuración en `/etc/str/str.env`, `ufw`, el respaldo con `str-backup.timer`, los certificados con `certificados.sh` y
las actualizaciones con `update.sh`. Con `dotnet run`, STR arranca en `Development`: aplica las migraciones solo,
enciende el simulador, no exige HTTPS y toma la configuración de desarrollo de `appsettings.json`, que se suscribe al
Sizer. Eso no sirve en la planta, ni para pruebas.

El usuario decidió el 29 de diciembre de 2026:

- Windows es solo para estas pruebas, y producción sigue en Linux.
- STR corre como servicio de Windows.
- PostgreSQL va en Docker Desktop.

## Decisión

- **Servicio de Windows.** `Program.cs` llama a `UseWindowsService` (paquete `Microsoft.Extensions.Hosting.WindowsServices`).
  Fuera de un servicio de Windows, incluido Linux con systemd, no hace nada. El servicio «STR» corre como LocalSystem y
  se reinicia si falla (`sc.exe failure`).
- **Configuración.** La misma de Linux, en `C:\STR\config\str.env`, con la plantilla `deploy/windows/str.env.example`,
  que trae las rutas de Windows. `deploy/windows/str.ps1 config` la pasa a las variables del servicio en el registro,
  y siempre agrega `ASPNETCORE_ENVIRONMENT=Production`.
- **Base.** PostgreSQL 17 en Docker Desktop con `deploy/windows/docker-compose.yml`:
  - escucha solo en `127.0.0.1`;
  - se reinicia con Docker;
  - usa un volumen propio (proyecto `str-planta`), distinto del de desarrollo.

  El usuario `str`, sin superusuario, y su base se crean como en Linux. Las migraciones se aplican con el mismo
  `migraciones.sql`, dentro del contenedor.
- **Certificados.** `certificados.sh` corre en la máquina Linux donde se arma el paquete, con `STR_CA_DIR` y
  `STR_TLS_DIR`. Al servidor de Windows solo van `ca.crt`, `str.crt` y `str.key`; la llave de la autoridad nunca pasa
  por él.
- **Respaldos.** `str.ps1 respaldo` corre `pg_dump` dentro del contenedor, deja el archivo en `C:\STR\respaldos` con el
  mismo nombre que en Linux (`str-AAAAMMDD-HHMMSS.dump`) y borra los de más de 30 días. Lo corre una tarea programada
  diaria. `Backup__Directory` apunta ahí, y la vista Técnico avisa igual que en Linux.
- **Primer administrador y diagnóstico.** `str.ps1 admin` hace lo que `admin.sh`. `str.ps1 consola` corre la API en
  primer plano con `str.env`, para ver por qué no arranca sin correr `Str.Api.exe` a mano con la configuración de
  desarrollo.
- **Logs.** Al Visor de eventos solo van advertencias y errores, que es lo que ASP.NET Core trae por omisión en Windows.
  No se sube a «Information»: las líneas de cada request llevarían la clave del callback del Sizer (ADR 0025).
- **Actualizaciones.** A mano, con los pasos de la guía de Windows: no hay `update.sh` para Windows.

## Consecuencias

- **Docker Desktop solo tiene soporte en Windows 10 y 11**, no en Windows Server. Si el servidor de pruebas es Windows
  Server, la base va con una de las alternativas de abajo.
- **Docker Desktop arranca con la sesión de Windows, no al encender.** Sin sesión iniciada no hay base. STR arranca igual
  y lo marca en rojo, y vuelve solo cuando la base responde. Si hace falta que arranque sin sesión, la planta decide si
  usa un inicio de sesión automático.
- **LocalSystem tiene más permisos que el usuario `str` de Linux.** Se acepta en un servidor de pruebas, con todo
  `C:\STR` (el ejecutable, las llaves de la cookie, la configuración y los respaldos) solo para el sistema y los
  administradores: si no, heredaría de `C:\` el permiso «Modificar» para cualquier usuario, y cambiar `Str.Api.exe`
  daría LocalSystem. Además, las variables del servicio, con la contraseña de la base, se pueden leer en el registro
  desde cualquier cuenta de esa máquina. Por eso, en ella solo deben tener cuenta Soporte y los administradores.
- **Apagar el servicio puede cortar la baja del Sizer.** Con la suscripción al Sizer encendida, darse de baja tarda unos
  40 s, y Windows puede cortarlo al apagar el equipo; STR quedaría suscrito en el Sizer. Con la suscripción apagada no
  pasa.
- **No se probó en Windows.** En Linux se probaron:
  - el paquete `win-x64`, el `docker-compose.yml`, las migraciones y los certificados;
  - `str.ps1` con PowerShell 7, y su sintaxis contra Windows PowerShell 5.1 con PSScriptAnalyzer;
  - la API en producción con la plantilla.

  El servicio, Docker Desktop, el firewall y la tarea programada se prueban en el servidor de la planta.

## Alternativas

- **NSSM u otro envoltorio de servicios:** sin cambiar el código, pero es una herramienta de terceros que hay que
  instalar y mantener.
- **Tarea programada al arrancar:** sin cambiar el código, pero no reinicia a STR si se cae.
- **PostgreSQL instalado en Windows, sin Docker:** arranca al encender, sin sesión. El usuario eligió Docker.
- **Docker Engine en WSL, sin Docker Desktop:** puede arrancar sin sesión, pero cuesta más instalarlo.
