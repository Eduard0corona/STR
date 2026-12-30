# Servidor de pruebas en Windows

Cómo instalar STR en el servidor de pruebas de la planta, que es Windows, con PostgreSQL en Docker Desktop
([ADR 0027](decisiones/0027-servidor-de-pruebas-en-windows.md)). Producción sigue en Linux, con
[instalacion-planta.md](instalacion-planta.md). Esta guía solo trae lo que cambia en Windows. Lo demás sale de la guía
de Linux, igual:
- los datos que hay que juntar (sección 1);
- `str.env` línea por línea (sección 6);
- usuarios, pantallas y dispositivos (7);
- Sizer (8), PLC (9) y la lista para la primera fruta (11);
- la referencia de opciones (12).

**No uses `dotnet run` en la planta.** Arranca en `Development`: aplica las migraciones solo, enciende el simulador, no
exige HTTPS y toma la configuración de desarrollo de `appsettings.json`, que se suscribe al Sizer de esa IP.

**Estado:** no se ha probado en Windows. En Linux se probó:
- el paquete `win-x64`, el `docker-compose.yml`, las migraciones y los certificados;
- `str.ps1` con PowerShell 7 (`clave`, `respaldo`, `admin` y `consola`), y su sintaxis contra Windows PowerShell 5.1;
- la API en producción con la plantilla de Windows, con las rutas cambiadas.

El servicio, Docker Desktop, el firewall de Windows y la tarea programada se prueban en el servidor de la planta.

## Lo que cambia respecto a Linux

| | Linux (producción) | Windows (pruebas) |
|---|---|---|
| STR | Servicio de systemd, como el usuario `str` | Servicio de Windows «STR», como LocalSystem |
| Base | PostgreSQL instalado en el servidor | PostgreSQL 17 en Docker Desktop, solo en `127.0.0.1` |
| Configuración | `/etc/str/str.env` | `C:\STR\config\str.env`, que `str.ps1 config` pasa a las variables del servicio |
| Certificado | `certificados.sh` en el servidor | `certificados.sh` en la máquina Linux donde se arma el paquete; al servidor van tres archivos |
| Primer administrador | `admin.sh` | `str.ps1 admin` |
| Respaldos | `str-backup.timer` | Una tarea programada con `str.ps1 respaldo` |
| Actualizar | `update.sh` | A mano (sección 9) |
| Logs | journald | Visor de eventos: solo advertencias y errores |
| Firewall | `ufw` | Firewall de Windows |

Tres cosas que hay que saber:

- **Docker Desktop arranca cuando alguien inicia sesión en Windows, no al encender.** Sin sesión iniciada no hay base.
  STR arranca igual y la marca en rojo en la vista Técnico, y vuelve solo cuando la base responde. Deja la sesión
  iniciada y bloqueada (Windows + L). Si hace falta que arranque sin nadie, la planta decide si usa un inicio de sesión
  automático.
- **STR corre como LocalSystem**, con más permisos que en Linux. Las variables del servicio, con la contraseña de la
  base, se pueden leer en el registro desde cualquier cuenta de esa máquina. Por eso, en este servidor solo deben tener
  cuenta Soporte y los administradores.
- **Con la suscripción al Sizer encendida, apagar Windows puede dejar a STR suscrito en el Sizer.** Darse de baja tarda
  unos 40 s y Windows puede cortarlo. Con la suscripción apagada, como viene, no pasa.

## 1. Requisitos

- Windows 10 u 11 Pro o Enterprise, de 64 bits, con WSL2 para Docker Desktop. **Docker Desktop no tiene soporte en
  Windows Server.** En un Windows Server, la base tendría que ir de otra forma, como PostgreSQL instalado en Windows o
  Docker Engine en WSL ([ADR 0027](decisiones/0027-servidor-de-pruebas-en-windows.md), «Alternativas»); esta guía no la
  cubre.
- La IP fija del servidor, ya configurada: el certificado la lleva.
- La hora sincronizada: `w32tm /query /status` dice de dónde la toma.
- Que nada más use el 443 ni el 5080, por ejemplo IIS. `Get-NetTCPConnection -LocalPort 443,5080 -State Listen` no
  debe mostrar nada.
- No hace falta instalar .NET: la API va autocontenida.

Todos los comandos van en **PowerShell como administrador**. Al abrir la ventana, permite los scripts de STR solo en
ella:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
```

## 2. Docker Desktop

1. Instala Docker Desktop, con WSL2.
2. En Settings → General, activa «Start Docker Desktop when you sign in to your computer».
3. Comprueba con `docker version`: debe mostrar el cliente y el servidor.

## 3. El paquete y el certificado

En la máquina Linux donde se arma el paquete, con el repositorio, el SDK de .NET 10 y Node:

```bash
STR_RUNTIME=win-x64 deploy/publish.sh out/str-win

# La autoridad de la planta y el certificado del servidor de Windows, fuera de /etc/str.
sudo STR_CA_DIR=$HOME/str-ca STR_TLS_DIR=$HOME/str-tls STR_GROUP=$(id -gn) deploy/certificados.sh autoridad
sudo STR_CA_DIR=$HOME/str-ca STR_TLS_DIR=$HOME/str-tls STR_GROUP=$(id -gn) deploy/certificados.sh servidor <ip-del-servidor> [nombre]
```

Antes de copiar nada, crea en el servidor las carpetas y deja **todo `C:\STR`** solo para el sistema y los
administradores. Si no, heredan de `C:\` el permiso «Modificar» para cualquier usuario de la máquina, y cualquier
cuenta podría:
- cambiar `Str.Api.exe`, que corre como LocalSystem;
- leer las llaves de la cookie de sesión (`datos\llaves`, sin cifrar) y hacerse pasar por un administrador;
- leer los respaldos, que traen la base completa.

Los SID sirven igual en un Windows en español:

```powershell
New-Item -ItemType Directory -Force C:\STR\config\tls, C:\STR\datos\llaves, C:\STR\respaldos | Out-Null
icacls C:\STR /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F"
icacls C:\STR                          # solo NT AUTHORITY\SYSTEM y BUILTIN\Administradores
```

Después copia al servidor de Windows:

| De | A |
|---|---|
| `out/str-win/api`, `out/str-win/web`, `out/str-win/deploy`, `out/str-win/migraciones.sql`, `out/str-win/VERSION` | `C:\STR\` |
| `$HOME/str-ca/ca.crt`, `$HOME/str-tls/str.crt`, `$HOME/str-tls/str.key` | `C:\STR\config\tls\` |

La llave de la autoridad, `$HOME/str-ca/ca.key`, **no va al servidor**. Es de root, porque `certificados.sh` corre con
`sudo`: cópiala con `sudo cp` al medio externo que se guarda bajo llave, y bórrala con
`sudo shred -u $HOME/str-ca/ca.key`, como en Linux ([instalacion-planta.md, sección 5](instalacion-planta.md#5-certificado-https)).
`ca.crt` es el que se instala en cada dispositivo.

Lo que se copia dentro de `C:\STR` toma esos permisos.

## 4. Base de datos

```powershell
# La contraseña del superusuario postgres, en un archivo dentro de C:\STR\config.
"STR_POSTGRES_PASSWORD=$(C:\STR\deploy\windows\str.ps1 clave)" | Set-Content C:\STR\config\postgres.env -Encoding ascii
docker compose --env-file C:\STR\config\postgres.env -f C:\STR\deploy\windows\docker-compose.yml up -d

# El usuario str y su base, como en Linux. \password pide la contraseña sin mostrarla: genérala con str.ps1 clave y
# guárdala donde la planta guarde sus contraseñas, porque va en str.env.
C:\STR\deploy\windows\str.ps1 clave
docker exec -it str-postgres psql -U postgres -c "CREATE ROLE str LOGIN"
docker exec -it str-postgres psql -U postgres -c "\password str"
docker exec -it str-postgres createdb -U postgres -O str str

# El esquema, con el mismo script que en Linux.
docker cp C:\STR\migraciones.sql str-postgres:/tmp/migraciones.sql
docker exec str-postgres psql -U str -d str -v ON_ERROR_STOP=1 -q -f /tmp/migraciones.sql
```

La base solo escucha en `127.0.0.1`: no se abre a la red, y no hace falta regla en el firewall. El contenedor vuelve a
arrancar cuando arranca Docker Desktop. Los datos quedan en el volumen `str-planta_str_pgdata`, que no se borra al
quitar el contenedor.

## 5. Configuración

```powershell
Copy-Item C:\STR\deploy\windows\str.env.example C:\STR\config\str.env
C:\STR\deploy\windows\str.ps1 clave     # la clave del callback del Sizer
notepad C:\STR\config\str.env
```

Llénalo con la tabla de [instalacion-planta.md, sección 6](instalacion-planta.md#strenv-línea-por-línea): las mismas
líneas, y las rutas ya vienen de Windows.

- `Password=CAMBIAR` lleva la contraseña del usuario `str` de la sección 4.
- `IP-DE-STR` es la IP de este servidor que alcanza la PC del Sizer.
- Al final de `Sizer__CallbackUrl` va la clave que acabas de generar.

## 6. El servicio

```powershell
New-Service -Name STR -BinaryPathName '"C:\STR\api\Str.Api.exe"' -DisplayName 'STR, sistema de trazabilidad' -StartupType Automatic
# Si STR se cae, Windows lo vuelve a arrancar. Usa sc.exe, no sc: en PowerShell, sc es otro comando.
sc.exe failure STR reset= 86400 actions= restart/10000/restart/10000/restart/60000
# Pasa str.env a las variables del servicio, siempre en producción.
C:\STR\deploy\windows\str.ps1 config
Start-Service STR
Get-Service STR
```

Cada vez que cambies `str.env`, vuelve a correr `str.ps1 config`, que también reinicia STR.

Si no arranca, revisa sus errores en el Visor de eventos (sección 10). Para verlos en pantalla, corre STR en esa
ventana con su configuración:

```powershell
Stop-Service STR
C:\STR\deploy\windows\str.ps1 consola    # Ctrl+C para salir; después, Start-Service STR
```

No corras `C:\STR\api\Str.Api.exe` directamente: sin la configuración de `str.env`, toma la de desarrollo y se suscribe
al Sizer.

## 7. Primer administrador, firewall y respaldo

```powershell
C:\STR\deploy\windows\str.ps1 admin crear <usuario> "<Nombre Apellido>"
```

Pide la contraseña dos veces, sin mostrarla. Si se olvida, o el administrador queda bloqueado, se recupera con
`str.ps1 admin restablecer <usuario>`. Los demás usuarios y las pantallas se dan de alta en el dashboard, como en Linux.

```powershell
New-NetFirewallRule -DisplayName 'STR HTTPS' -Direction Inbound -Protocol TCP -LocalPort 443 -RemoteAddress <red de planta> -Action Allow
New-NetFirewallRule -DisplayName 'STR integraciones' -Direction Inbound -Protocol TCP -LocalPort 5080 -RemoteAddress <IP del Sizer>,<red del PLC> -Action Allow
```

El respaldo diario corre como el usuario que inicia sesión para Docker Desktop:

```powershell
$accion = New-ScheduledTaskAction -Execute powershell.exe -Argument '-NoProfile -ExecutionPolicy Bypass -File C:\STR\deploy\windows\str.ps1 respaldo'
$hora = New-ScheduledTaskTrigger -Daily -At 2:30am
$quien = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Highest
Register-ScheduledTask -TaskName 'STR respaldo' -Action $accion -Trigger $hora -Principal $quien
Start-ScheduledTask -TaskName 'STR respaldo'
Get-ChildItem C:\STR\respaldos
```

`str.ps1 respaldo` usa `pg_dump` dentro del contenedor y comprueba que el respaldo se pueda leer. Lo deja en
`C:\STR\respaldos` y borra los de más de 30 días. Un respaldo en el mismo disco no sirve si el disco falla: a dónde se
copian es la pregunta E12.

## 8. Comprobar

Instala la autoridad también en este servidor, para abrir el dashboard y comprobar HTTPS desde aquí:

```powershell
Import-Certificate -FilePath C:\STR\config\tls\ca.crt -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
Get-Service STR                                         # Running
curl.exe -s http://127.0.0.1:5080/health                # {"status":"ok"}
curl.exe -s http://127.0.0.1:5080/health/ready          # {"database":"ok","version":"1.0.0+<commit>"}
curl.exe -sS --ssl-no-revoke https://<ip-del-servidor>/health   # {"status":"ok"} por HTTPS
Get-Content C:\STR\VERSION
```

Usa `curl.exe`: en Windows PowerShell, `curl` es otro comando. `--ssl-no-revoke` hace falta porque el `curl.exe` de
Windows revisa si el certificado fue revocado, y la autoridad propia no publica lista de revocación: sin esa opción,
falla con `0x80092012` aunque HTTPS esté bien. Los navegadores no tienen ese problema. Después, la lista del dashboard de
[instalacion-planta.md, sección 10](instalacion-planta.md#10-comprobar-la-instalación): en la vista Técnico, «Respaldo»
apunta a `C:\STR\respaldos`.

## 9. Actualizar y volver atrás

Copia el paquete nuevo a `C:\STR\nueva`, dentro de la carpeta protegida: en otra parte de `C:\`, cualquier cuenta
podría cambiar su `Str.Api.exe` antes de que lo instales.

```powershell
C:\STR\deploy\windows\str.ps1 respaldo
Stop-Service STR
docker cp C:\STR\nueva\migraciones.sql str-postgres:/tmp/migraciones.sql
docker exec str-postgres psql -U str -d str -v ON_ERROR_STOP=1 -q -f /tmp/migraciones.sql

# La versión de antes queda en C:\STR\anterior para volver a ella.
Remove-Item -Recurse -Force C:\STR\anterior -ErrorAction SilentlyContinue
New-Item -ItemType Directory C:\STR\anterior | Out-Null
Move-Item C:\STR\api, C:\STR\web, C:\STR\deploy, C:\STR\VERSION C:\STR\anterior
Copy-Item -Recurse C:\STR\nueva\api, C:\STR\nueva\web, C:\STR\nueva\deploy, C:\STR\nueva\VERSION C:\STR
Remove-Item -Recurse -Force C:\STR\nueva
Start-Service STR
```

- `C:\STR\config` no se toca.
- Si la versión nueva agrega opciones, vienen en `C:\STR\deploy\windows\str.env.example`. Agrégalas a `str.env` y
  corre `str.ps1 config`.
- Comprueba como en la sección 8.

Para volver, detén STR, regresa `api`, `web`, `deploy` y `VERSION` desde `C:\STR\anterior` y arráncalo. Las migraciones
no se deshacen, igual que en Linux ([despliegue.md, sección 4](despliegue.md#4-actualizar-una-versión)).

## 10. Logs y restaurar un respaldo

Al Visor de eventos (Registros de Windows → Aplicación) van las advertencias y los errores de STR, con el origen
`Str.Api`:

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Str.Api' } -MaxEvents 20 | Format-List TimeCreated, LevelDisplayName, Message
```

**No subas ese log a «Information»:** las líneas de cada request llevarían la clave del callback del Sizer. Para saber
si el Sizer está mandando, usa en la vista Técnico la tarjeta del Sizer y el panel «Eventos del Sizer».

Restaurar regresa la base a la hora del respaldo, con los mismos cuidados que en Linux
([despliegue.md, sección 6](despliegue.md#6-respaldos)):

```powershell
Stop-Service STR
docker cp C:\STR\respaldos\str-AAAAMMDD-HHMMSS.dump str-postgres:/tmp/restaurar.dump
docker exec str-postgres pg_restore -U postgres --clean --if-exists -d str /tmp/restaurar.dump
Start-Service STR
```
