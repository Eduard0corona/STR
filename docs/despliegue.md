# Despliegue en planta

Cómo instalar, actualizar y operar STR en el servidor de planta. La decisión y sus alternativas están en el
[ADR 0015](decisiones/0015-despliegue-en-planta.md).

Para una instalación nueva, sigue [instalacion-planta.md](instalacion-planta.md). Esa guía va de punta a punta, en orden,
e incluye lo que se configura fuera de STR: la red, el Sizer, el PLC y los dispositivos. También tiene la lista para la
primera fruta y la referencia de todas las opciones. Aquí queda el porqué de cada comando, y lo que pasa después:
actualizar, operar y respaldar.

## Supuestos (PROVISIONAL)

- Un servidor Linux x64 con systemd, en la red de planta junto al Sizer y el PLC. La distribución y la arquitectura
  están por confirmar.
- PostgreSQL 17 en el mismo servidor.
- Un solo servidor: si se cae, STR se detiene. Qué hace la línea en ese caso y si hace falta un respaldo es la
  pregunta E12 ([preguntas-abiertas.md](preguntas-abiertas.md)).
- El dashboard pide usuario y contraseña, y cada quien ve lo de su rol (ADR 0022). Va por HTTPS (ADR 0021). El
  callback del Sizer pide la clave que va al final de `Sizer__CallbackUrl` (ADR 0025): genérala y ponla al instalar
  (sección 3). El PLC todavía entra sin credencial, hasta que el mecatrónico confirme cómo mandar la suya (M15). Igual
  que la API del Sizer, STR no debe quedar expuesto a internet.

## Qué se instala

| Ruta | Qué es |
|---|---|
| `/opt/str/api` | La API, autocontenida: no hace falta instalar .NET. |
| `/opt/str/web` | El dashboard compilado. Lo sirve la misma API (`Web__Root`). |
| `/opt/str/deploy` | `backup.sh`, `update.sh`, `certificados.sh` y las unidades de systemd. |
| `/opt/str/anterior` | La versión de antes de la última actualización, para volver a ella (sección 4). |
| `/etc/str/str.env` | La configuración, con la contraseña de la base. Dueño `root:str`, permisos 640. |
| `/etc/str/ca` | La autoridad certificadora de la planta (`ca.crt`). Su llave, `ca.key`, no se queda aquí: va a un medio externo (ADR 0021). |
| `/etc/str/tls` | El certificado HTTPS del servidor y su llave (`str.crt`, `str.key`). Dueño `root:str`, permisos 640. |
| `/var/backups/str` | Los respaldos diarios. Dueño `postgres`, grupo `str` (STR los lista para la vista Técnico), permisos 750. |
| `/etc/systemd/system/` | `str-api.service`, `str-backup.service` y `str-backup.timer`. |

## 1. Armar el paquete

En una máquina con el repositorio, .NET 10 SDK y Node 24, en el commit que se va a desplegar:

```bash
deploy/publish.sh            # deja todo en out/str
# Si /tmp/str-nueva ya existe, scp copia la versión nueva dentro (/tmp/str-nueva/str) y se instalaría la anterior.
ssh usuario@servidor rm -rf /tmp/str-nueva
scp -r out/str usuario@servidor:/tmp/str-nueva
```

`out/str` lleva `api/`, `web/`, `migraciones.sql` (idempotente), `deploy/` y `VERSION` (el commit).

## 2. Preparar el servidor (una sola vez)

```bash
sudo useradd --system --home-dir /opt/str --shell /usr/sbin/nologin str
sudo install -d -o root -g root -m 755 /opt/str
sudo install -d -o root -g str -m 750 /etc/str
sudo install -d -o postgres -g str -m 750 /var/backups/str

# Usuario y base de STR en PostgreSQL. \password pide la contraseña sin dejarla en el historial.
sudo -u postgres psql -c "CREATE ROLE str LOGIN"
sudo -u postgres psql -c "\password str"
sudo -u postgres createdb -O str str
```

Abre los puertos desde la red de planta. Por el 443 (HTTPS) entran el dashboard y la API; por el 5080 (HTTP) llegan
los eventos del Sizer y los requests del PLC. Con `ufw`:

```bash
sudo ufw allow from <red de planta> to any port 443 proto tcp
sudo ufw allow from <red de planta> to any port 5080 proto tcp
```

### Certificado HTTPS

STR usa un certificado emitido por una autoridad propia de la planta (ADR 0021). Con la IP fija del servidor, y su
nombre si la red tiene uno:

```bash
sudo /tmp/str-nueva/deploy/certificados.sh autoridad
sudo /tmp/str-nueva/deploy/certificados.sh servidor <ip-del-servidor> [nombre]
```

Luego, **saca la llave de la autoridad del servidor**: cópiala a una memoria USB u otro medio que se guarde bajo llave
y bórrala con `sudo shred -u /etc/str/ca/ca.key`. Quien tenga esa llave puede emitir certificados que los navegadores
de la planta aceptarían como STR. Se vuelve a necesitar para renovar el certificado (vence a los 2 años; la vista
Técnico avisa 30 días antes) o si cambia la IP del servidor: el certificado lleva la IP, y con otra el navegador lo
rechaza.

Al renovarlo, reinicia STR (`sudo systemctl restart str-api`): Kestrel carga el certificado al arrancar. La tarjeta
«Certificado» lee el archivo del disco, así que se pone en verde aunque no se haya reiniciado. Para ver la fecha del
que STR sirve de verdad:

```bash
echo | openssl s_client -connect <ip-del-servidor>:443 2>/dev/null | openssl x509 -noout -enddate
```

Instala `/etc/str/ca/ca.crt` **una vez en cada dispositivo** que abra el dashboard. Es público: sácalo con
`sudo cp /etc/str/ca/ca.crt /tmp/ && sudo chmod 644 /tmp/ca.crt` y cópialo como quieras (USB, `scp`, correo):

- **Windows:** doble clic en `ca.crt` → Instalar certificado → Equipo local → «Colocar todos los certificados en el
  siguiente almacén» → Entidades de certificación raíz de confianza. Chrome y Edge lo toman de ahí; Firefox, si tiene
  activada `security.enterprise_roots.enabled` (o se importa en su propio almacén).
- **Android:** Ajustes → Seguridad → Cifrado y credenciales → Instalar un certificado → Certificado de CA.
- **iPad / iPhone:** abrir `ca.crt` (por correo o AirDrop) → Ajustes → Perfil descargado → Instalar; luego Ajustes →
  General → Información → Ajustes de confianza de certificados → activar «STR autoridad de la planta».

Sin la autoridad instalada, el navegador muestra una advertencia: no la aceptes; instala la autoridad.

## 3. Primera instalación

```bash
cd /tmp/str-nueva

# Crea el esquema en la base vacía. Detalle en el README, «Migraciones».
psql -h localhost -U str -d str -v ON_ERROR_STOP=1 -f migraciones.sql

sudo cp -r api web deploy VERSION /opt/str/
sudo cp deploy/systemd/str-api.service deploy/systemd/str-backup.service deploy/systemd/str-backup.timer \
  /etc/systemd/system/
sudo systemctl daemon-reload

# La configuración va antes de arrancar: sin /etc/str/str.env la unidad no arranca.
sudo install -o root -g str -m 640 deploy/str.env.example /etc/str/str.env
sudoedit /etc/str/str.env    # contraseña de la base, IP del Sizer y de STR, clave del callback, salidas con bin filler

sudo systemctl enable --now str-api str-backup.timer

# El primer administrador. Pide la contraseña dos veces, sin mostrarla. Los demás usuarios los crea él en el dashboard.
sudo /opt/str/deploy/admin.sh crear <usuario> "<Nombre Apellido>"
```

Sin un administrador nadie puede entrar al dashboard: todo lo que no es `/health` ni `/integrations/*` pide sesión.
La contraseña lleva al menos 12 caracteres, sin reglas de símbolos; STR rechaza las comunes y las que llevan el nombre
de usuario. Una frase de varias palabras sirve. El administrador entra por `https://<ip-del-servidor>` y en la vista
**Usuarios** da de alta a los demás con una contraseña temporal, que cada quien cambia al entrar. Roles y qué ve cada uno: ADR 0022.

Las PC o monitores de la línea que solo muestran Operación o la salud no usan un usuario: un administrador los da de
alta en **Usuarios**, «Pantallas de la planta», y desde el navegador de esa PC entra con su usuario y usa «Registrar
este navegador». Su sesión se cambia por la de la pantalla, que no se cierra por falta de uso y dura 30 días (ADR 0024).
Para quitar una, «Revocar».

Si se olvida la contraseña del único administrador, o se bloqueó tras 5 intentos fallidos (15 minutos):
`sudo /opt/str/deploy/admin.sh restablecer <usuario>` pone una nueva, lo desbloquea, lo activa y le devuelve el rol
Admin. Queda en la bitácora como hecho
desde el servidor.

La conexión de la plantilla lleva `Maximum Pool Size=30`: déjalo. PostgreSQL le deja a un rol sin `SUPERUSER` 97 de
sus 100 conexiones, y sin ese tope Npgsql abre hasta 100; en una ráfaga del PLC, PostgreSQL rechazaría conexiones y el
PLC recibiría `503` ([prueba de carga](pruebas/2026-12-14-carga-plc-v1.md)).

La lista de salidas con bin filler queda exactamente con las líneas `Traceability__BinOutletIds__N` del archivo, desde
el 0 y sin saltar números; sin ninguna, todas las salidas cuentan como bin filler (pregunta E13).

Las banderas que escriben en el Sizer vienen apagadas en la plantilla. Mientras `Sizer__SubscribeOnStartup` siga
en `false`, STR no recibe eventos del Sizer; encenderla es una decisión aparte (CLAUDE.md, «API del Sizer»).

Para comprobar, aquí y después de cada actualización:

```bash
systemctl status str-api
sudo curl --cacert /etc/str/ca/ca.crt https://<ip-del-servidor>/health   # {"status":"ok"} por HTTPS
curl http://localhost:5080/health      # {"status":"ok"}
curl http://localhost:5080/health/ready   # {"database":"ok","version":"<commit>"}; solo responde desde el servidor
cat /opt/str/VERSION                   # el commit instalado: el mismo que out/str/VERSION donde se armó
```

y abre `https://<ip-del-servidor>` en un navegador con la autoridad instalada: sin advertencias, pide usuario y
contraseña, y tras entrar el encabezado debe decir «Tiempo real: conectado». «Certificado», en la vista Técnico, dice hasta cuándo vale. En la vista
Técnico, «Salud de las conexiones» dice qué falta (por ejemplo, si el Sizer no alcanza la dirección del callback) y
«Configuración» muestra con qué valores arrancó STR. «Respaldo» sale en amarillo hasta el primer respaldo; para no
esperar a la noche, `sudo systemctl start str-backup.service`.

## 4. Actualizar una versión

`/etc/str/str.env` no se toca: se queda con la configuración de la planta. Si la versión nueva agrega opciones, las
trae `deploy/str.env.example`. Un cambio en una línea que ya existe no llega así; esos van aquí, y se aplican con
`sudoedit /etc/str/str.env` antes de arrancar:

- **Desde la clave del callback del Sizer (ADR 0025, diciembre de 2026):** `Sizer__CallbackUrl` lleva una clave al
  final: `http://IP-DE-STR:5080/integrations/sizer/events/<clave>`, con una de `openssl rand -hex 24`. Sin ella STR
  sigue aceptando el callback sin clave, como antes, y la vista Técnico lo marca en «Configuración». El Sizer recibe la
  URL nueva al suscribirse; no hay que tocar nada en su PC.
- **Desde usuarios y roles (ADR 0022, diciembre de 2026):** necesita HTTPS ya funcionando (el punto siguiente): la
  cookie de sesión solo viaja por HTTPS, y por HTTP nadie podría entrar. `str.env` no cambia. Después de actualizar,
  nadie entra al dashboard hasta que haya un administrador: créalo en seguida con
  `sudo /opt/str/deploy/admin.sh crear <usuario> "<Nombre>"` y da de alta a los demás desde la vista Usuarios. El PLC
  y el Sizer siguen igual. `update.sh` comprueba con `/health/ready`, porque `/api` ya pide sesión. La unidad nueva
  crea `/var/lib/str` (de `str`, 0700), donde STR guarda las llaves que cifran la cookie: así un reinicio no cierra las
  sesiones. No entra al respaldo y no hace falta: si se pierde, solo hay que volver a entrar.
  Por el 5080 ya solo responden `/integrations/*` y `/health`: el dashboard abierto por HTTP va a HTTPS antes de
  pedir la contraseña. `docs/pruebas/volumen/medir-volumen.ps1` necesita entonces `-StrUsuario` (Soporte o Admin) y
  `-Str https://<ip-del-servidor>`.
- **Desde HTTPS con autoridad propia (ADR 0021, diciembre de 2026):** en este orden.
  1. Antes de actualizar, crea la autoridad y el certificado (sección 2, «Certificado HTTPS») y abre el 443 en el
     firewall. No toques todavía `str.env`.
  2. Actualiza con `update.sh` como siempre. La versión nueva trae la unidad de systemd con el permiso para escuchar en
     el 443, y sigue por HTTP en el 5080 mientras `str.env` diga `Urls=...`.
  3. Después, en `str.env` cambia la línea `Urls=...` por las cuatro `Kestrel__Endpoints__...` de la plantilla y
     reinicia con `sudo systemctl restart str-api`. Comprueba con `sudo curl --cacert /etc/str/ca/ca.crt https://<ip>/health`.

  Al revés no funciona: la versión de antes no tiene ese permiso, y con `str.env` pidiendo el 443 no arranca. Por lo
  mismo, `update.sh --volver` a una versión de antes de HTTPS se detiene sin cambiar nada y pide regresar `str.env` a
  `Urls=http://0.0.0.0:5080` primero. Si `str.env` apunta a un certificado que no existe, STR no arranca, y
  `journalctl -u str-api` dice qué archivo falta. Sin las líneas nuevas, STR sigue solo por HTTP y «Certificado» sale
  en gris.
- **Desde el respaldo visible en la vista Técnico (ADR 0020, diciembre de 2026):** agrega
  `Backup__Directory=/var/backups/str` y corre `sudo chgrp str /var/backups/str`, para que STR pueda listar los
  respaldos. Sin la línea, «Respaldo» sale en gris en la vista Técnico; sin el grupo, en rojo, con el motivo.
- **Desde la prueba de carga del 14 de diciembre de 2026:** `ConnectionStrings__Str` termina en
  `;Maximum Pool Size=30`. Sin él, en una ráfaga del PLC PostgreSQL rechaza conexiones y el PLC recibe `503`
  ([prueba de carga](pruebas/2026-12-14-carga-plc-v1.md)). Para comprobarlo sin mostrar la contraseña,
  `sudo grep -c "^ConnectionStrings__Str=.*Maximum Pool Size" /etc/str/str.env` da `1` si la conexión ya lo lleva; un
  comentario con esas palabras no cuenta.

Copia el paquete nuevo (`out/str`) al servidor, por ejemplo a `/tmp/str-nueva`, y desde ahí:

```bash
cd /tmp/str-nueva
sudo deploy/update.sh
```

`deploy/update.sh` hace lo mismo que los pasos a mano de abajo, en ese orden, y se detiene al primer error:

1. **Comprueba, sin detener STR:**
   - que el paquete esté completo y que haya una instalación;
   - que entre a la base como `str` (pide la contraseña una vez, o la toma de `PGPASSWORD`);
   - que haya espacio.

   Muestra la versión instalada y la nueva, las migraciones que faltan y las claves que trae la plantilla y no tiene
   `/etc/str/str.env`, solo sus nombres. Pide confirmación (`--si` la omite).
2. **Respalda la base** (`str-backup.service`). Si el respaldo falla, para ahí sin haber cambiado nada.
3. **Detiene STR y aplica las migraciones.**
4. **Cambia los archivos.** La versión instalada pasa a `/opt/str/anterior`, se copia la nueva y se recargan las
   unidades de systemd. `VERSION` se copia al final. `/opt/str/anterior` es la única copia de la versión de antes, así
   que no se toca en dos casos, y solo se vuelve a copiar la nueva:
   - si la versión del paquete ya estaba instalada (por ejemplo, al volver a correr el script tras corregir
     `str.env`);
   - si `/opt/str` no tiene `VERSION` y `anterior` sí, porque una corrida se cortó copiando los archivos (sesión
     caída, disco lleno).
5. **Arranca STR y comprueba**, esperando hasta 90 s:
   - que responda `/health`;
   - que alcance la base y diga el commit nuevo (`/health/ready`, que solo responde desde el mismo servidor). Al volver
     a una versión de antes de los usuarios, que no lo tiene, usa `/api/overview` y `/api/status` como antes.

Todo queda en `/var/log/str-actualizacion-AAAAMMDD-HHMMSS.log`, sin la contraseña. Si algo falla, dice qué hacer según
hasta dónde llegó. Al terminar, abre la vista Técnico y revisa la salud de las conexiones.

### Volver a la versión anterior

```bash
sudo /opt/str/deploy/update.sh --volver
```

Lo que quede sin procesar en el inbox lo va a procesar la versión anterior. Si no conoce su tipo, por ejemplo las
lecturas del contrato v1 al volver a una versión de antes de ese contrato, lo reintenta 10 veces, detiene la cola
mientras tanto y lo abandona; un mensaje abandonado no se puede reprocesar. Lo más seguro es volver con la línea
detenida, para que el PLC no mande nada, y con el inbox vacío.

Por eso el script revisa el inbox dos veces (pide la contraseña de la base, o la toma de `PGPASSWORD`) y muestra lo
que queda sin procesar, por origen y tipo:

1. **Antes de detener STR.** Con `--si`, si queda algo o no pudo revisarlo, para ahí sin cambiar nada.
2. **Ya con STR detenido**, porque lo que entró en medio, o lo que el apagado dejó a medias, solo se ve entonces. Si
   queda algo, con `--si` vuelve a arrancar la versión instalada sin cambiar nada; sin `--si` pregunta si regresa de
   todos modos.

Luego regresa lo que quedó en `/opt/str/anterior` y comprueba que arranque con esa versión. La que se descarta queda
en `/opt/str/descartada`. La base se queda como está: las migraciones de la versión descartada no se
deshacen. Suelen ser compatibles con la anterior, porque agregan tablas o columnas, pero lo que agregó la versión
descartada no funciona mientras corre la anterior. Por ejemplo, al volver a una versión de antes de la recepción v1
del PLC, `POST /integrations/plc/v1/reception/reads` no existe y el PLC recibe `404`. Si la anterior no arranca por
las migraciones, hay que restaurar el respaldo que se hizo antes de actualizar (sección 6, con sus cuidados).

### Paso a paso, sin el script

```bash
cd /tmp/str-nueva

# Respaldo antes de tocar nada.
sudo systemctl start str-backup.service

# STR se detiene mientras se actualiza. El Sizer guarda los eventos que no pudo entregar y STR recupera lo que falte
# al volver; qué hace el PLC mientras tanto está por confirmar (M4).
sudo systemctl stop str-api

# Migraciones: el script solo aplica lo que falte. Detalle en el README, «Migraciones».
psql -h localhost -U str -d str -v ON_ERROR_STOP=1 -f migraciones.sql

sudo rm -rf /opt/str/api /opt/str/web /opt/str/deploy
sudo cp -r api web deploy VERSION /opt/str/
sudo cp deploy/systemd/str-api.service deploy/systemd/str-backup.service deploy/systemd/str-backup.timer \
  /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl start str-api
```

Luego comprueba como en la primera instalación.

## 5. Operación

Qué hacer cuando algo falla, por síntoma, y qué mandar a soporte: [operacion.md](operacion.md). Aquí va lo que se hace
en el servidor.

- **Salud:** la vista Técnico muestra cada componente en verde, amarillo, rojo o gris, y la pestaña lleva una insignia
  si alguno pide atención. También lista cuándo no estuvo corriendo STR en los últimos 30 días: lo que mandó el PLC en
  esos huecos pudo no llegar, según si el PLC reenvía lo que no pudo entregar (pregunta M4; ADR 0016).
- **Si no llegan eventos del Sizer:** la tarjeta del Sizer en la vista Técnico dice qué revisar. Para ir más a fondo:
  1. Que `Sizer__CallbackUrl` tenga la IP de este servidor que alcanza la PC del Sizer, no `localhost`. La vista
     Técnico la muestra en «Configuración». Con `localhost` el Sizer acepta la suscripción, pero se manda los eventos
     a sí mismo; la tarjeta lo marca en rojo.
  2. Que el firewall de este servidor deje entrar al puerto 5080 desde la PC del Sizer. Desde esa PC, en PowerShell:

     ```powershell
     Invoke-WebRequest -Method Post -Uri "http://IP-DE-STR:5080/integrations/sizer/events/CLAVE" -Body "prueba $(Get-Date -Format o)" -ContentType "application/json" -UseBasicParsing
     ```

     Con la clave de `Sizer__CallbackUrl` en lugar de `CLAVE`. Debe responder 200 (401 si la clave no es la
     configurada; 404 si falta, o si `Sizer__CallbackUrl` no lleva clave y se usó la ruta con clave), y en «Eventos
     del Sizer» aparece una entrada «formato no reconocido» con ese texto. No toca
     lotes ni packs. El texto lleva la hora porque el mismo texto se guarda una sola vez.

     Esta prueba cuenta como algo que llegó por el callback: la tarjeta del Sizer pasa a verde aunque el Sizer no esté
     mandando. Sigue así hasta que la recuperación traiga eventos que el callback no entregó, o hasta reiniciar STR.
     Que el Sizer manda lo confirma el paso 3, no la tarjeta.
  3. Que el Sizer esté mandando: cada evento que llega por el callback deja en el log una línea
     `Callback del Sizer recibido desde <IP>.` Si no hay ninguna, revisa en el log si el Sizer
     rechazó la suscripción y que la línea esté generando eventos de `Sizer:Events` (packs que se completan o un
     cambio de lote).

  Mientras el callback no llega, STR trae los eventos con `GetEvents` cada `Sizer__ResubscribeMinutes` (10 min), y
  la tarjeta avisa que solo llegan por la recuperación (ADR 0017).
- **Logs:** van a journald, cada línea con su nivel. `journalctl -u str-api -f` para seguirlos,
  `journalctl -u str-api -p warning --since today` para ver solo avisos y errores. Cuánto se guarda lo define
  journald (`SystemMaxUse` en `/etc/systemd/journald.conf`).
- **Si no arranca:** `journalctl -u str-api -n 50`. Las causas más probables son una migración que falta (la API
  dice cuál) o `Web__Root` sin el dashboard (lo dice). Tras 5 fallos en 5 minutos systemd deja de intentarlo:
  corrige la causa y corre `sudo systemctl reset-failed str-api && sudo systemctl start str-api`.
- **Si arranca pero no guarda nada:** una contraseña equivocada o la base caída no impiden arrancar. La API deja el
  aviso «No se pudo consultar la base» en el log y lo que llegue no se puede guardar. `/health` no lo nota, porque
  no consulta la base; `/api/overview` responde 500.
- **Detener:** `sudo systemctl stop str-api`. Si está suscrito al Sizer, tarda hasta unos 40 s porque se da de baja
  con 5 s entre llamadas (ADR 0014); systemd le da 120. Si alargas `Sizer__MinSecondsBetweenCalls`, la API se da
  pausa × eventos + 20 s: pasando de 25 s con 4 eventos, sube `TimeoutStopSec` en la unidad, o systemd la detiene a
  mitad de la baja y STR queda suscrito en el Sizer.

## 6. Respaldos

`str-backup.timer` respalda la base todos los días a las 02:30 (o al encender, si el servidor estaba apagado) en
`/var/backups/str`, con `pg_dump` en formato custom, y borra los respaldos de más de 30 días.

```bash
systemctl list-timers str-backup.timer       # cuándo fue el último y cuándo toca el siguiente
journalctl -u str-backup                     # cómo le fue
ls -lh /var/backups/str
sudo systemctl start str-backup.service      # uno a mano
```

- `pg_dump` tiene que ser de la misma versión mayor que el servidor de PostgreSQL, o más nueva.
- Si el respaldo falla, el servicio queda en `failed` (`systemctl --failed`) y no deja archivos a medias.
- La vista Técnico pone «Respaldo» en rojo si el último tiene más de `Backup__MaxAgeHours` (26 h, por omisión) o si
  STR no puede leer la carpeta (ADR 0020). Mira solo los archivos: el motivo de una falla está en
  `journalctl -u str-backup`.
- Un respaldo en el mismo disco no sirve si el disco falla. Hay que copiarlos fuera del servidor; a dónde depende de
  la planta (E12).
- Para otra base o servidor: `PGHOST`, `PGUSER` y `PGPASSWORD` en `/etc/str/backup.env`.

Restaurar regresa la base a la hora del respaldo. Es para un desastre (disco dañado, base corrupta), no para deshacer
un error, porque lo que pasó después no vuelve igual:

- Lo que mandó el PLC después del respaldo (lecturas, pesos y bins de salida) se pierde: el PLC no lo reenvía.
- Con `Sizer__SubscribeOnStartup` encendida, al arrancar STR le pide al Sizer los eventos posteriores al respaldo
  (`SizerEventRecovery`). Los `PackComplete` de ese periodo vuelven sin bin, porque sus bins se perdieron, y el
  siguiente bin real de cada salida se liga con el pack más antiguo sin bin: trazabilidad equivocada, también en lo
  que va al ERP.
- El ERP ya recibió bins que STR deja de conocer.

Todavía no hay una forma segura de conciliarlo («Pendiente»). Si hay que restaurar antes, arranca con
`Sizer__SubscribeOnStartup=false` y no la enciendas sin decidir qué hacer con esos packs: al encenderla, la
recuperación los trae igual.

Para restaurar uno:

```bash
sudo systemctl stop str-api
sudo -u postgres pg_restore --clean --if-exists -d str /var/backups/str/str-AAAAMMDD-HHMMSS.dump
sudo systemctl start str-api
```

## 7. Pendiente

- Si hace falta un servidor de respaldo y a dónde se copian los respaldos (E12).
- Cómo restaurar un respaldo sin ligar packs con bins equivocados: qué hacer con los `PackComplete` que STR recupera
  del Sizer, con lo que el PLC mandó después del respaldo y con lo que el ERP ya recibió (sección 6; E12).
- Lo que falta del diseño de seguridad (`docs/superpowers/specs/2026-12-17-seguridad-design.md`): las claves del PLC y
  del Sizer, con el 5080 solo para integraciones (fase 4). Las pantallas de la línea ya están, sin PIN (ADR 0024). El
  acceso desde fuera de la planta queda para una versión futura.
- La distribución y la arquitectura del servidor (`deploy/publish.sh` arma `linux-x64` por defecto; `STR_RUNTIME`
  lo cambia).
- **Quitar el panel «Simulador de la línea» antes de salir a producción.** Se deja mientras se configura la planta
  (decisión del 4 de diciembre de 2026), pero **no se usa en cuanto pase fruta real por la línea**. Lo que manda
  entra a la base real y se liga con los datos reales. Viene apagado (`Simulator__Enabled`, ADR 0026): encendido, solo
  lo ven Soporte y Admin, sus pasos van por `/api/sim` con la sesión y quedan en la bitácora, y la salud muestra
  «Simulador» en rojo, también en las pantallas. Mientras esté encendido:
  - El paso 4 se lleva el pack real más antiguo sin bin de esa salida. Desde ahí, cada bin real de la salida queda
    con el pack del anterior, también en lo que va al ERP.
  - Los pasos 1 y 2 van por el contrato v1 con la estación `simulador`: no se cruzan con las lecturas ni con los
    pesos de la estación real. Pero una lectura del simulador con el código de un lote real sí cambia ese lote:
    - Si está pendiente, lo activa con la hora de la prueba, sin que haya pasado fruta. Con
      `Traceability:ActivateBatchesInSizer` encendida, además manda `ChangeBatch` al Sizer, que cambia de lote en
      toda la máquina.
    - Si está cerrado, el bin queda en revisión, y liberarlo en Operación reabre el lote (E2, E8).
    - Sus bins y sus pesos cuentan en la entrada del lote.
  - El paso 3 no funciona fuera de desarrollo, porque `/api/sim/pack-complete` solo existe en `Development`.

  Los lotes ya se registran en Operación, con el rol Supervisor, así que quitarlo no deja a la planta sin forma de
  registrarlos. Si el ERP llega a dar los lotes (E1, E17), ese registro manual puede cambiar. Está en `web/src/Simulator.tsx`, se usa en `App.tsx` y lo describe el README («Simular el flujo»).
