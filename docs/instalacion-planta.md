# Instalación en planta: guía completa

Todo lo que hay que hacer para dejar STR funcionando en la planta, en orden: los datos que hay que juntar, la red, el
servidor, la base, el certificado, STR y su configuración, los usuarios y los dispositivos, y lo que se configura en el
Sizer y en el PLC. Cada paso dice quién lo hace y cómo se comprueba.

Para el servidor de pruebas de la planta, que hoy es Windows con PostgreSQL en Docker Desktop, sigue
[instalacion-windows-pruebas.md](instalacion-windows-pruebas.md), que trae solo lo que cambia.

[despliegue.md](despliegue.md) tiene el porqué de cada comando y lo que pasa después de instalar: actualizar
(sección 4), operar (5) y respaldar (6). Si algo falla, [operacion.md](operacion.md) lo busca por síntoma.

**Estado:** se recorrió entera, de principio a fin, en un contenedor limpio con systemd real (Ubuntu 24.04, PostgreSQL
16) el 27 de diciembre de 2026 ([resultados](pruebas/2026-12-27-instalacion-limpia.md)). No se ha probado en el
servidor de planta, ni con el Sizer, el PLC o los dispositivos reales. Lo marcado **Pendiente** depende de una pregunta
abierta con la planta ([preguntas-abiertas.md](preguntas-abiertas.md)).

## El orden

| Paso | Qué | Quién |
|---|---|---|
| [1](#1-datos-que-hay-que-tener-antes) | Juntar los datos de la planta | Soporte, con el encargado, el mecatrónico y TI de la planta |
| [2](#2-red-y-puertos) | Red y puertos | TI de la planta y Soporte |
| [3](#3-preparar-el-servidor) | Sistema operativo, paquetes, firewall, usuario y carpetas | Soporte |
| [4](#4-base-de-datos) | PostgreSQL: usuario y base de STR | Soporte |
| [5](#5-certificado-https) | Autoridad de la planta y certificado del servidor | Soporte, con quien guarde la llave de la autoridad |
| [6](#6-instalar-str-y-su-configuración) | Paquete, migraciones, archivos, `str.env` y servicio | Soporte |
| [7](#7-usuarios-pantallas-y-dispositivos) | Primer administrador, usuarios, pantallas y la autoridad en cada dispositivo | Soporte y el administrador |
| [8](#8-sizer) | Lo que se configura para el Sizer | Soporte, con TOMRA o quien administre la PC del Sizer |
| [9](#9-plc) | Lo que configura el mecatrónico en el PLC | Mecatrónico, con Soporte |
| [10](#10-comprobar-la-instalación) | Comprobar todo | Soporte |
| [11](#11-antes-de-que-pase-fruta) | Lista para la primera fruta | Soporte y el encargado |

La sección [12](#12-referencia-todas-las-opciones) es la referencia de todas las opciones de configuración.

## 1. Datos que hay que tener antes

Sin estos datos la instalación se queda a medias. La última columna es para llenarla en una copia impresa. Las
contraseñas y la clave del callback no van aquí: se generan en el momento y no se anotan en ningún documento.

| Dato | Para qué | Quién lo da | Valor |
|---|---|---|---|
| IP fija del servidor en la red de trazabilidad | El certificado lleva la IP; es la dirección del dashboard y la que usa el Sizer para mandar eventos (`Sizer__CallbackUrl`). | TI de la planta | |
| IP del servidor en la red del PLC | El servidor tiene una conexión a cada red (M9). Es a donde el PLC manda sus requests. | TI de la planta y el mecatrónico | |
| Nombre del servidor en la red, si lo hay | Va en el certificado junto con la IP. | TI de la planta | |
| Rango de la red de planta y del equipo de Soporte | Las reglas del firewall (sección 3). | TI de la planta | |
| IP de la PC del Sizer | `Sizer__BaseUrl`. La Web API del Sizer escucha en el 8001. | TOMRA o el encargado | |
| Salidas del Sizer que llenan bins | `Traceability__BinOutletIds`. **Pendiente (E13).** | El encargado | |
| Estaciones del PLC (nombres) | `Plc__Stations` y el campo `station` de cada request. Se acuerdan con el mecatrónico. | El mecatrónico | |
| Si la salida que manda el PLC usa la numeración del Sizer | Para ligar el bin de salida con el pack de su salida. **Pendiente (M6).** | El mecatrónico | |
| Usuario y nombre del primer administrador | `admin.sh crear` (sección 7). | El encargado | |
| Personas que usan STR y su rol | Las da de alta el administrador (sección 7). | El encargado | |
| PC o monitores de la línea y qué muestran (Operación, Salud o las dos) | Pantallas de la planta (sección 7). | El encargado | |
| Dispositivos que abren el dashboard | En cada uno se instala la autoridad de la planta (sección 7). | El encargado | |
| Navegador y versión de cada uno de esos dispositivos, incluidos los monitores de la línea | El dashboard pide Chrome o Edge 111, Safari 16.4 o Firefox 128, o más nuevos. Si no se puede actualizar, hay que cambiar el dispositivo: en uno más viejo puede verse mal o quedar sin estilos ni colores de estado. | El encargado y TI de la planta | |
| Quién guarda la llave de la autoridad y en qué medio | Una memoria USB u otro medio guardado bajo llave, fuera del servidor (sección 5). | El encargado | |
| A dónde se copian los respaldos fuera del servidor | Un respaldo en el mismo disco no sirve si el disco falla. **Pendiente (E12).** | El encargado | |

## 2. Red y puertos

| Desde | Hacia | Puerto | Para qué |
|---|---|---|---|
| PC, tablets, teléfonos y pantallas de la línea | STR | 443/TCP (HTTPS) | Dashboard, API y tiempo real. |
| PC del Sizer | STR, por su IP en la red de trazabilidad | 5080/TCP (HTTP) | El Sizer manda los eventos al callback. |
| PLC (o el equipo que mande los requests) | STR, por su IP en la red del PLC | 5080/TCP (HTTP) | Lecturas, decisiones, pesos, bins de salida y latido (contrato v1). Pasará a HTTPS cuando se resuelva M15. |
| STR | PC del Sizer | 8001/TCP (HTTP) | La Web API del Sizer: suscripción y recuperación de eventos. |
| STR | PostgreSQL, en el mismo servidor | 5432/TCP, solo `localhost` | La base. No se abre a la red. |
| Equipo de Soporte | STR | 22/TCP (SSH) | Instalar, actualizar y revisar. |

- **Nada va a internet ni viene de internet.** La API del Sizer no tiene autenticación ni cifrado, y STR tampoco debe
  quedar expuesto. El acceso desde fuera de la planta queda para una versión futura.
- Por el 5080 STR solo atiende `/integrations/*` y `/health`. Lo demás lo manda a HTTPS (ADR 0021).
- Que `/integrations` deje de responder por el 443 todavía está pendiente: depende de por dónde mande el PLC por
  HTTPS.

Las reglas del firewall del servidor de STR se ponen en la sección 3, ya con `ufw` instalado.

En la PC del Sizer, quien la administre (TOMRA o la planta) se asegura de que:

- su firewall deje entrar al 8001 desde la IP de STR;
- pueda llegar al 5080 de STR. Se comprueba en la sección 8.

## 3. Preparar el servidor

**Requisitos**

- Linux x64 con systemd. La distribución y la arquitectura de planta están por confirmar. `deploy/publish.sh` arma
  `linux-x64`, y `STR_RUNTIME` lo cambia.
- La IP fija de la sección 1, ya configurada. El certificado lleva la IP, y con otra el navegador lo rechaza.
- **Disco:** la API ocupa unos 115 MB. Se guardan hasta tres copias (la instalada, `/opt/str/anterior` y
  `/opt/str/descartada`), más 30 días de respaldos de la base. `update.sh` revisa el espacio antes de empezar.

**La hora**

Deja la hora sincronizada con NTP. De ella dependen la vigencia del certificado, el cierre de las sesiones, la edad del
respaldo y el aviso de latido perdido:

```bash
timedatectl                                      # «System clock synchronized: yes»
sudo timedatectl set-timezone <zona de la planta>   # para leer los logs y los nombres de los respaldos en hora local
```

Si `timedatectl` dice «NTP service: n/a», falta el servicio de NTP:

```bash
sudo apt install -y systemd-timesyncd
sudo timedatectl set-ntp true
```

Si la planta tiene su propio servidor de hora, va en `NTP=` de `/etc/systemd/timesyncd.conf`.

**Paquetes**

En Ubuntu:

```bash
sudo apt update
sudo apt install -y postgresql postgresql-client openssl curl ufw libicu74
```

- `pg_dump` (de `postgresql-client`) tiene que ser de la misma versión mayor que el servidor de PostgreSQL, o más
  nueva. Si no, el respaldo falla.
- No hace falta instalar .NET: la API va autocontenida. Sí necesita ICU (`libicu74` en Ubuntu 24.04; el número cambia
  con la versión). Llega con PostgreSQL, pero va en la lista por si la base está en otro servidor.
- PostgreSQL arranca solo al instalarse: `systemctl is-active postgresql` dice `active`.

**Firewall**

Permite primero el SSH: si se enciende el firewall sin él, se pierde la sesión. `ufw enable` pide confirmarlo.

```bash
sudo ufw allow from <red de Soporte> to any port 22 proto tcp
sudo ufw allow from <red de planta> to any port 443 proto tcp
sudo ufw allow from <IP de la PC del Sizer> to any port 5080 proto tcp
sudo ufw allow from <red del PLC> to any port 5080 proto tcp
sudo ufw enable
sudo ufw status numbered
```

**Usuario y carpetas**

```bash
sudo useradd --system --home-dir /opt/str --shell /usr/sbin/nologin str
sudo install -d -o root -g root -m 755 /opt/str
sudo install -d -o root -g str -m 750 /etc/str
sudo install -d -o postgres -g str -m 750 /var/backups/str
```

`/var/backups/str` es del grupo `str` para que STR pueda listar los respaldos y avisar en la vista Técnico si el
último es viejo (ADR 0020). `/var/lib/str`, donde STR guarda las llaves de la cookie de sesión, lo crea systemd al
arrancar el servicio.

**Logs**

Los logs van a journald. Define cuánto se guarda en `/etc/systemd/journald.conf`, por ejemplo con `SystemMaxUse=2G`, y
luego `sudo systemctl restart systemd-journald`. El tope lo decide la planta según el disco.

## 4. Base de datos

```bash
# \password pide la contraseña sin dejarla en el historial. Genérala larga (por ejemplo, openssl rand -base64 24)
# y guárdala solo donde la planta guarde sus contraseñas: va en str.env y nada más.
sudo -u postgres psql -c "CREATE ROLE str LOGIN"
sudo -u postgres psql -c "\password str"
sudo -u postgres createdb -O str str
```

- **PostgreSQL escucha solo en `localhost`, como viene.** No cambies `listen_addresses` ni abras el 5432 en el
  firewall.
- STR entra por TCP a `localhost` con usuario y contraseña. El respaldo entra como `postgres` por el socket, sin
  contraseña. Las dos formas ya vienen permitidas en el `pg_hba.conf` de Ubuntu.
- **Conexiones:** no bajes `max_connections` de 100. La conexión de STR lleva `Maximum Pool Size=30` (sección 6), que
  deja lugar para el respaldo y para entrar con `psql` ([prueba de carga](pruebas/2026-12-14-carga-plc-v1.md)).

## 5. Certificado HTTPS

STR usa un certificado emitido por una autoridad propia de la planta ([ADR 0021](decisiones/0021-https-con-autoridad-propia.md)).
Primero arma el paquete y cópialo al servidor (sección 6, primer paso): los scripts vienen en él.

```bash
sudo /tmp/str-nueva/deploy/certificados.sh autoridad
sudo /tmp/str-nueva/deploy/certificados.sh servidor <ip-del-servidor> [nombre]
```

Luego **saca la llave de la autoridad del servidor**:

1. Copia `/etc/str/ca/ca.key` al medio externo de la sección 1.
2. Bórrala del servidor con `sudo shred -u /etc/str/ca/ca.key`.

Quien tenga esa llave puede emitir certificados que los navegadores de la planta aceptarían como STR. Vuelve a hacer
falta para renovar el certificado o si cambia la IP del servidor. El certificado vence a los 2 años, y la vista Técnico
avisa 30 días antes.

`/etc/str/ca/ca.crt` es público: es lo que se instala en cada dispositivo (sección 7). Renovar, comprobar el certificado
que STR sirve de verdad e instalarlo por sistema operativo: [despliegue.md, sección 2](despliegue.md#certificado-https).

## 6. Instalar STR y su configuración

**Armar el paquete.** En una máquina con el repositorio, el SDK de .NET 10 y Node 24, en el commit que se va a instalar:

```bash
deploy/publish.sh            # deja todo en out/str
ssh usuario@servidor rm -rf /tmp/str-nueva
scp -r out/str usuario@servidor:/tmp/str-nueva
```

**Instalar.** En el servidor:

```bash
cd /tmp/str-nueva

# El esquema en la base vacía (idempotente). Pide la contraseña de la base.
psql -h localhost -U str -d str -v ON_ERROR_STOP=1 -f migraciones.sql

sudo cp -r api web deploy VERSION /opt/str/
sudo cp deploy/systemd/str-api.service deploy/systemd/str-backup.service deploy/systemd/str-backup.timer \
  /etc/systemd/system/
sudo systemctl daemon-reload

# La configuración va antes de arrancar: sin /etc/str/str.env el servicio no arranca.
sudo install -o root -g str -m 640 deploy/str.env.example /etc/str/str.env
openssl rand -hex 24         # la clave del callback del Sizer, para Sizer__CallbackUrl
sudoedit /etc/str/str.env    # línea por línea, con la tabla de abajo

sudo systemctl enable --now str-api str-backup.timer
```

### `str.env`, línea por línea

`/etc/str/str.env` lleva la contraseña de la base: dueño `root:str`, permisos 640, y no se copia a ningún otro lado. Las
claves llevan `__` donde `appsettings.json` lleva `:`.

| Línea | Qué poner | De dónde sale |
|---|---|---|
| `ConnectionStrings__Str` | Cambia solo `Password=CAMBIAR` por la contraseña de la sección 4. **Deja `Maximum Pool Size=30`**: sin él, en una ráfaga del PLC PostgreSQL rechaza conexiones y el PLC recibe `503`. | Sección 4 |
| `Kestrel__Endpoints__Https__Url`, `…__Certificate__Path`, `…__Certificate__KeyPath`, `Kestrel__Endpoints__Http__Url` | Déjalas como vienen: HTTPS en el 443 con el certificado de `/etc/str/tls`, y HTTP en el 5080. | Sección 5 |
| `Web__Root` | Déjala en `/opt/str/web`: es el dashboard que sirve la API. | — |
| `Plant__Name` | Opcional: descoméntala con el nombre de la planta, sin comillas. Sale en el inicio de sesión, así que lo ve cualquiera en la red. | El encargado |
| `Sizer__BaseUrl` | `http://<IP de la PC del Sizer>:8001/` | Sección 1 |
| `Sizer__CallbackUrl` | `http://<IP de STR en la red de trazabilidad>:5080/integrations/sizer/events/<clave>`. La IP es la que alcanza la PC del Sizer, nunca `localhost`. La clave es la de `openssl rand -hex 24`, de 24 caracteres o más: STR rechaza el callback con una más corta o con el marcador `CLAVE`. | Secciones 1 y 6 |
| `Sizer__SubscribeOnStartup` | Déjala en `false`. Encenderla es una decisión aparte (sección 8). **No borres la línea:** el `appsettings.json` del paquete la trae hoy en `true`, y sin la línea STR se suscribiría al Sizer al arrancar. | — |
| `Traceability__ActivateBatchesInSizer` | Déjala en `false` (sección 8). | — |
| `Traceability__BinOutletIds__0`, `__1`, … | **Los valores de la plantilla (1, 2, 3) son de ejemplo:** cámbialos por las salidas que llenan bins, una línea por salida, desde el 0 y sin saltar números. Sin ninguna línea, todas las salidas cuentan como bin filler. | Sección 1, **Pendiente (E13)** |
| `Plc__Stations__0`, `__1`, … | Descoméntala y pon una línea por estación del PLC. Con la lista, STR solo acepta el latido de esas estaciones; sin ella, el de cualquiera hasta 32. | Sección 1 |
| `Backup__Directory` | Déjala en `/var/backups/str`. | — |
| `Simulator__Enabled` | Déjala comentada: el simulador queda apagado (sección 11). | — |
| Las demás comentadas | Déjalas comentadas salvo que haga falta otro valor (sección 12). | — |

Tampoco borres `Sizer__BaseUrl` ni `Sizer__CallbackUrl`. Sin ellas, STR toma las de `appsettings.json`, que son de
desarrollo: una IP de pruebas y `localhost`.

Después de cambiar `str.env`, reinicia con `sudo systemctl restart str-api`. La vista Técnico, en «Configuración»,
muestra con qué valores arrancó, sin secretos.

## 7. Usuarios, pantallas y dispositivos

**Primer administrador.** Sin él nadie entra al dashboard:

```bash
sudo /opt/str/deploy/admin.sh crear <usuario> "<Nombre Apellido>"
```

Pide la contraseña dos veces, sin mostrarla:

- 12 caracteres o más, sin reglas de símbolos. Una frase de varias palabras sirve.
- STR rechaza las contraseñas comunes y las que llevan el nombre de usuario.

Si se olvida, o el administrador queda bloqueado tras 5 intentos fallidos, se recupera con
`sudo /opt/str/deploy/admin.sh restablecer <usuario>`.

**Usuarios.** El administrador entra por `https://<ip-del-servidor>` y en la vista **Usuarios** da de alta a los demás
con una contraseña temporal, que cada quien cambia al entrar. Qué ve cada rol ([ADR 0022](decisiones/0022-usuarios-y-roles.md)):

| Rol | Ve |
|---|---|
| Operador | Operación |
| Supervisor | Operación, con el panel «Registrar lote», y Trazabilidad |
| Calidad | Operación, Trazabilidad y Bitácora |
| Duenos | Resumen, donde entra: lo del día y sus lotes. También Operación, Trazabilidad, Bitácora y Apariencia, donde elige el tema de color de toda la planta |
| Soporte | Operación, Trazabilidad, Técnico y, si está encendido, Simulador |
| Admin | Lo de Soporte, más Usuarios y Bitácora |

Registrar lotes pide el rol Supervisor. Mientras el ERP no dé los lotes, así es como entran a STR (E1, E17).

**Pantallas de la planta.** Las PC o monitores de la línea que solo muestran Operación o la salud no usan un usuario
([ADR 0024](decisiones/0024-pantallas-registradas.md)):

1. Un administrador da de alta la pantalla en **Usuarios**, «Pantallas de la planta», con un nombre único y su vista.
2. En el navegador de esa PC, el administrador entra con su usuario y usa «Registrar este navegador».
3. Su sesión se cambia por la de la pantalla, que no se cierra por falta de uso y dura 30 días. Para quitarla,
   «Revocar».

**La autoridad en cada dispositivo.** Instala `/etc/str/ca/ca.crt` una vez en cada PC, tablet, teléfono y pantalla que
abra el dashboard. Los pasos para Windows, Android e iPad o iPhone están en [despliegue.md, sección 2](despliegue.md#certificado-https).
Sin la autoridad, el navegador muestra una advertencia: no la aceptes; instala la autoridad.

## 8. Sizer

STR habla con la Web API del Sizer: le pide que mande los eventos al callback y recupera los que se perdieron.
**Toda llamada bloquea la pantalla del operador del Sizer**, así que STR hace una a la vez y con al menos 5 s entre una
y otra (ADR 0014). No llames a la API del Sizer a mano para probarla.

**Que STR alcance al Sizer.** Desde el servidor de STR, solo abre la conexión y no hace ninguna llamada:

```bash
timeout 3 bash -c '</dev/tcp/<IP de la PC del Sizer>/8001' && echo "el 8001 responde"
```

**Que el Sizer alcance a STR.** Desde la PC del Sizer, en PowerShell:

```powershell
Invoke-WebRequest -Method Post -Uri "http://IP-DE-STR:5080/integrations/sizer/events/CLAVE" -Body "prueba $(Get-Date -Format o)" -ContentType "application/json" -UseBasicParsing
```

Pon la clave de `Sizer__CallbackUrl` en lugar de `CLAVE`. Debe responder 200 (401 si la clave no es la configurada), y
en el panel «Eventos del Sizer» de la vista Técnico aparece una entrada «formato no reconocido» con ese texto. No toca
lotes ni packs. Con `Sizer__SubscribeOnStartup` apagada, la tarjeta del Sizer sigue en gris: lo que confirma la prueba
es el 200 y esa entrada. Con la suscripción encendida, la prueba pone la tarjeta en verde aunque el Sizer no esté
mandando. Lo que confirma que manda es la línea `Callback del Sizer recibido desde <IP>` en el log
([despliegue.md, sección 5](despliegue.md#5-operación)).

**En el Sizer**

- Los lotes se identifican por su campo `Name`, que tiene que ser el mismo código que se registra en STR y que lee el
  PLC. Es un supuesto provisional: en qué campo va el código del ERP es la pregunta E9.
- Quién crea los lotes en el Sizer, el operador o STR, es la pregunta E8. Mientras no se decida, los crea el operador
  como hoy.
- No hay que capturar nada de STR en la PC del Sizer: STR le da la dirección del callback, con su clave, al suscribirse.
- STR se suscribe a `PackComplete`, `BatchChangeStarted`, `BatchChange` y `BatchStageChanged`, por su nombre exacto
  (`Sizer:Events`, en `appsettings.json`). No cambies la lista ni uses comodines: con comodines el Sizer cambia la
  numeración de los ids, y la recuperación y las claves de idempotencia dejan de servir.

**Las banderas que escriben en el Sizer.** Vienen apagadas y no se encienden sin que el usuario lo pida
(CLAUDE.md, «API del Sizer»).

- `Sizer__SubscribeOnStartup`: mientras siga en `false`, STR no recibe ningún evento del Sizer. Sin eventos no hay
  packs, y los bins de salida no se ligan con nada. Encenderla es lo que conecta STR con el Sizer. Se decide antes de
  la primera fruta (sección 11).
  - Para encenderla: `true` en `str.env`, `sudo systemctl restart str-api` y revisar la tarjeta del Sizer en la vista
    Técnico.
  - Después de restaurar un respaldo no se enciende sin decidir qué hacer con los packs que recupera
    ([despliegue.md, sección 6](despliegue.md#6-respaldos)).
- `Traceability__ActivateBatchesInSizer`: con ella, STR cambia el lote del Sizer al validar el primer bin de un lote.
  **No se enciende todavía.** Antes hay que resolver dos pendientes de diseño de CLAUDE.md:
  - si el Sizer no responde, el evento se reintenta en ciclo y se abandona;
  - liberar un bin de un lote cerrado lo reactivaría en toda la máquina (E2, E8, E15).

## 9. PLC

El PLC llama a STR por HTTP, con JSON. STR nunca llama al PLC. El contrato es el
[v1](integraciones/plc-contrato-v1.md), y lo marcado *Por confirmar* sigue abierto. Antes de programar el PLC se puede
probar contra STR con el [guion de prueba](pruebas/guion-plc-v1.md).

**Lo que configura el mecatrónico**

| Qué | Valor |
|---|---|
| Dirección base | `http://<IP de STR en la red del PLC>:5080/integrations/plc/v1/` |
| Lectura de lote en recepción | `POST …/reception/reads`. STR contesta `valid` o `review`, o `202` si no alcanzó a decidir en 3 s. |
| Estado de una lectura (tras un `202`) | `GET …/reception/reads/{station}/{requestId}` |
| Decisión del botón sobre un bin en revisión | `POST …/reception/decisions` |
| Peso de un bin de entrada | `POST …/reception/weights` |
| Bin de salida con su salida | `POST …/outbound-bins`. Si la salida usa la numeración del Sizer: **Pendiente (M6)**. |
| Latido | `POST …/heartbeat`, uno por estación cada 10 s. Sin latido por 30 s, la vista Técnico pone al PLC en rojo. |
| `station` | Los nombres acordados, iguales a los de `Plc__Stations`. De 1 a 64 caracteres: letras sin acentos, números, punto, guion o guion bajo. |
| `requestId` | Un consecutivo entero para todo el PLC, que no se reinicia. Un reenvío lleva el mismo id y el mismo contenido. |
| `occurredAt` | La hora del PLC en ISO 8601 con zona (`2026-12-11T08:15:30-07:00`). Sin zona, STR responde `400`. |
| Pesos | Kilogramos netos, como número. |
| Si STR no responde | Guarda en el CSV y reenvía con el mismo `requestId` y en orden. Que el reenvío lleve `"resent": true`: **Pendiente (M13)**. |

**Pendiente (M15):** que el PLC hable por HTTPS, con la autoridad de la planta instalada, y mande una clave en un
encabezado. Mientras tanto entra por HTTP en el 5080, sin clave. Por eso el firewall solo le abre el 5080 a la red del
PLC (sección 3).

**Al conectar el PLC**, revisa en la vista Técnico:

- la tarjeta del PLC, con el último latido de cada estación;
- «Requests del PLC rechazados»: cada `400` o `409` lleva su estación, su `requestId` y el motivo. Un `413` lleva solo
  el endpoint y el motivo, porque STR no lee un cuerpo de más de 64 KB.

Una estación de prueba que deja de mandar latido sigue en rojo hasta quitarla con «Quitar».

## 10. Comprobar la instalación

En el servidor:

```bash
systemctl status str-api
sudo curl --cacert /etc/str/ca/ca.crt https://<ip-del-servidor>/health   # {"status":"ok"} por HTTPS
curl http://localhost:5080/health                                         # {"status":"ok"}
curl http://localhost:5080/health/ready     # {"database":"ok","version":"1.0.0+<commit>"}; solo desde el servidor
cat /opt/str/VERSION                        # el commit instalado
sudo systemctl start str-backup.service     # el primer respaldo, sin esperar a las 02:30
ls -lh /var/backups/str
```

En un navegador con la autoridad instalada, abre `https://<ip-del-servidor>`:

- [ ] No hay advertencia de certificado y pide usuario y contraseña.
- [ ] Tras entrar, el encabezado dice «Tiempo real: conectado».
- [ ] En la vista Técnico, «Salud de las conexiones» tiene en verde STR, la base, «Certificado» y «Respaldo». El Sizer
      queda en gris mientras `Sizer__SubscribeOnStartup` siga apagada; el PLC, hasta que llegue su primer latido; y el
      ERP, hasta el primer bin de salida.
- [ ] En «Configuración», los valores son los de `str.env`: «Clave del callback» dice «configurada», y las estaciones
      del PLC son las de la lista.
- [ ] Desde la PC del Sizer, la prueba del callback de la sección 8 responde 200.
- [ ] Con el PLC conectado, cada estación tiene su latido y no hay requests rechazados.

Si algo no está en verde, la tarjeta dice qué revisar, y [operacion.md](operacion.md) lo explica por síntoma.
«Copiar diagnóstico», en la vista Técnico, junta todo en un texto para mandárselo a Soporte.

## 11. Antes de que pase fruta

- [ ] **El simulador apagado:** `Simulator__Enabled` sin encender, y «Simulador» no aparece en rojo en la salud. Lo
      que manda el simulador se liga con los packs, bins y pesos reales
      ([ADR 0026](decisiones/0026-simulador-por-https.md); [despliegue.md, sección 7](despliegue.md#7-pendiente)).
- [ ] **Los datos de prueba:** si se probó con el simulador o con el guion del PLC en esta base, esos lotes, bins y packs
      siguen en ella y cuentan en la trazabilidad. Decide con el encargado si se parte de una base limpia.
- [ ] **Las salidas con bin filler** son las reales, no las de ejemplo (`Traceability__BinOutletIds`, E13).
- [ ] **Las estaciones del PLC** están en `Plc__Stations`.
- [ ] **La clave del callback** está puesta: en «Configuración», «Clave del callback» dice «configurada».
- [ ] **La suscripción al Sizer** se decidió y se encendió (`Sizer__SubscribeOnStartup=true`, sección 8). Sin ella no
      llegan packs.
- [ ] **`Traceability__ActivateBatchesInSizer`** sigue apagada.
- [ ] **Los lotes del día** están registrados en Operación por un Supervisor.
- [ ] **El respaldo** corrió al menos una vez, y se decidió a dónde se copian fuera del servidor (E12).
- [ ] **La llave de la autoridad** ya no está en el servidor: `ls /etc/str/ca` no muestra `ca.key`. Quedan `ca.crt` y
      `ca.srl`, el consecutivo de los certificados que emite la autoridad; no lo borres.
- [ ] **Usuarios y pantallas** dados de alta, y la autoridad instalada en cada dispositivo.
- [ ] **El ERP:** hoy STR solo tiene el adaptador que escribe al log (`Traceability__ErpDestination=log`). Lo que va al
      ERP queda en el log de STR y no llega a ningún sistema hasta que se defina el destino (E10, E11).

## 12. Referencia: todas las opciones

Van en `/etc/str/str.env`, con `__` en lugar de `:`. Lo que no esté en `str.env` toma el valor del `appsettings.json`
del paquete o el valor por omisión del código. STR no arranca con un valor fuera de rango y dice cuál en
`journalctl -u str-api`.

### Conexión y servidor

| Clave | Por omisión | Qué hace | En planta |
|---|---|---|---|
| `ConnectionStrings__Str` | La de desarrollo (`appsettings.json`) | La conexión a PostgreSQL. | La de la plantilla, con la contraseña y `Maximum Pool Size=30`. |
| `Kestrel__Endpoints__Https__Url` | — | Dónde escucha HTTPS. Si existe, lo que llega por HTTP fuera de `/integrations` y `/health` va a HTTPS. | `https://0.0.0.0:443` |
| `Kestrel__Endpoints__Https__Certificate__Path` y `…__KeyPath` | — | El certificado y su llave. Si no existen, STR no arranca. La vista Técnico avisa antes de que el certificado venza. | `/etc/str/tls/str.crt` y `/etc/str/tls/str.key` |
| `Kestrel__Endpoints__Http__Url` | — | Dónde escucha HTTP, para el Sizer y el PLC. | `http://0.0.0.0:5080` |
| `Urls` | `http://0.0.0.0:5080` | Dónde escucha cuando no hay `Kestrel__Endpoints`. | No se usa: la reemplazan las de arriba. |
| `Web__Root` | — | La carpeta del dashboard compilado que sirve la API. Si no tiene el dashboard, STR no arranca. | `/opt/str/web` |
| `Plant__Name` | — | El nombre de la planta en el inicio de sesión. Sin él no se muestra ninguno. | El de la planta. |
| `DataProtection__KeysDirectory` | `/var/lib/str/keys` (de `StateDirectory` en la unidad) | Dónde guarda las llaves que cifran la cookie de sesión. Si se pierden, solo hay que volver a entrar. | No se pone. |
| `Auth__RequireHttps` | `true` | Cookie solo por HTTPS y redirección a HTTPS. | No se pone. `false` es solo para desarrollo. |
| `Auth__PersonIdleMinutes` | 30 | Solo acorta el cierre por falta de uso; un valor mayor se ignora. Es para pruebas. | No se pone. |
| `ASPNETCORE_ENVIRONMENT` | — | `Production` lo pone la unidad de systemd. En `Development`, STR aplicaría las migraciones solo. | No se toca. |

### Sizer

| Clave | Por omisión | Qué hace | En planta |
|---|---|---|---|
| `Sizer__BaseUrl` | La de desarrollo (`appsettings.json`) | La raíz de la Web API del Sizer. Sin ella STR no arranca. | `http://<IP del Sizer>:8001/` |
| `Sizer__CallbackUrl` | `localhost` (`appsettings.json`) | A dónde manda el Sizer los eventos, con la clave como último tramo (ADR 0025). Sin clave, STR acepta el callback sin clave y la vista Técnico lo marca. | La IP de STR que alcanza el Sizer, con una clave de 24 caracteres o más. |
| `Sizer__SubscribeOnStartup` | `true` en el `appsettings.json` actual | Suscribirse al Sizer al arrancar y recuperar lo perdido. Escribe en el Sizer. | `false` hasta decidirlo (sección 8). La línea no se borra. |
| `Sizer__Events__0`, … | Los 4 de `appsettings.json` | Los eventos a los que se suscribe, por nombre exacto. | No se pone. |
| `Sizer__ResubscribeMinutes` | 10 | Cada cuánto repite la suscripción y la recuperación (al menos 1). | No se pone. |
| `Sizer__MinSecondsBetweenCalls` | 5 | Pausa mínima entre llamadas al Sizer. Con menos de 5, STR no arranca. Si se sube de 25, también hay que subir `TimeoutStopSec` en la unidad ([despliegue.md, sección 5](despliegue.md#5-operación)). | No se pone. |
| `Sizer__RecoveryBatchSize` | 200 | Cuántos ids pide cada `GetEvents` al recuperar (al menos 10). | Bájalo solo si la vista Técnico muestra `GetEvents` fallando por timeout. |

### Trazabilidad y ERP

| Clave | Por omisión | Qué hace | En planta |
|---|---|---|---|
| `Traceability__BinOutletIds__0`, … | Vacía: todas las salidas | Las salidas del Sizer que llenan bins. | Las reales (E13). |
| `Traceability__ActivateBatchesInSizer` | `false` | Cambiar el lote del Sizer al validar el primer bin de un lote. Escribe en el Sizer. | `false` (sección 8). |
| `Traceability__ErpDestination` | `log` | El destino de lo que va al ERP. Hoy solo existe el adaptador que escribe al log. | `log` hasta que se defina el ERP (E10). |

### PLC

| Clave | Por omisión | Qué hace | En planta |
|---|---|---|---|
| `Plc__Stations__0`, … | Vacía: cualquiera, hasta 32 | Las estaciones de las que STR acepta el latido. Un nombre inválido detiene el arranque. | Las del mecatrónico. |
| `Plc__HeartbeatTimeoutSeconds` | 30 | Sin latido en ese tiempo, el PLC sale en rojo (al menos 1). | No se pone: con un latido cada 10 s, son tres perdidos. |
| `Plc__DecisionWaitMilliseconds` | 3000 | Cuánto espera STR a decidir una lectura antes de contestar `202` (de 0 a 4999, porque el PLC espera 5 s). | No se pone. |

### Respaldo y simulador

| Clave | Por omisión | Qué hace | En planta |
|---|---|---|---|
| `Backup__Directory` | Vacía: no se vigila | La carpeta que STR lista para la tarjeta «Respaldo». No hace el respaldo. | `/var/backups/str` |
| `Backup__MaxAgeHours` | 26 | «Respaldo» en rojo si el último tiene más horas (de 1 a 8760). | No se pone. |
| `Simulator__Enabled` | `false` | El panel «Simulador de la línea» y `/api/sim` (ADR 0026). | Apagado en cuanto pase fruta. |

### Fuera de `str.env`

| Dónde | Qué | Notas |
|---|---|---|
| `/etc/str/backup.env` (opcional) | `PGHOST`, `PGUSER`, `PGPASSWORD` para respaldar otra base u otro servidor; `STR_BACKUP_KEEP_DAYS` (30) para cambiar cuántos días se guardan. | Lo lee `str-backup.service`, y gana sobre los valores de la unidad. Una actualización no lo toca. |
| `str-backup.timer` | El respaldo corre a diario a las 02:30, o al encender si el servidor estaba apagado. | Para otra hora, `sudo systemctl edit str-backup.timer`: un archivo aparte, que `update.sh` no reemplaza al copiar las unidades. |
| `str-api.service` | `TimeoutStopSec=120`, el permiso para escuchar en el 443 y `/var/lib/str`. | No se edita el archivo: `update.sh` lo reemplaza. Un cambio va con `sudo systemctl edit str-api`. |
| `/etc/systemd/journald.conf` | Cuánto log se guarda (`SystemMaxUse`). | Sección 3. |

### Lo que no se configura

Estos valores están en el código, para que nadie los busque en `str.env`:

- **Sesión de una persona:** se cierra a los 30 minutos sin uso o a las 12 horas. Una pantalla dura 30 días.
- **Bloqueo:** 5 intentos fallidos bloquean 15 minutos, también para un nombre que no existe. Además, el límite es de
  10 inicios de sesión por minuto por IP.
- **`/integrations`:** cada request tiene un tope de 64 KB.
- **Certificados:** la autoridad dura 10 años y el del servidor 2.
- **Respaldos:** se guardan 30 días, salvo que `backup.env` diga otra cosa.
