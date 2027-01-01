# Operación: qué hacer cuando algo falla

Para quien atiende STR en planta. Va por síntoma: qué se ve, qué revisar y qué hacer. Lo que toca el servidor
(instalar, logs, reiniciar el servicio, respaldos) está en [despliegue.md](despliegue.md).

Casi todo empieza en la vista **Técnico** del dashboard (`#/tecnico`): la tarjeta de cada componente dice en una frase
qué pasa y qué revisar. La pestaña lleva una insignia si alguno pide atención.

## Antes de llamar a soporte

1. En la vista Técnico, **«Copiar diagnóstico»** (o «Descargar como .txt»). Junta la salud, lo que STR registró del
   Sizer, hasta dónde va la recuperación, los eventos sin procesar, cuándo no estuvo corriendo STR y la configuración,
   sin contraseñas. Si el navegador no deja copiarlo solo, lo muestra para seleccionarlo a mano.
2. Pégalo en el mensaje, con la hora aproximada en que empezó, qué se estaba haciendo en la línea (lote, salida, bin)
   y una captura de la pantalla donde se ve el problema.

## Los colores

| Color | Quiere decir |
|---|---|
| Verde | Funciona. |
| Amarillo | Algo transitorio o en espera: puede arreglarse solo, pero hay que vigilarlo. |
| Rojo | Necesita que alguien lo atienda. |
| Gris, «sin datos» | No hay de dónde saberlo: la base no responde, o el componente todavía no tiene actividad. No quiere decir que el equipo esté apagado. |

## El Sizer

| Lo que dice la tarjeta | Qué pasa | Qué hacer |
|---|---|---|
| «La última llamada al Sizer (…) falló» | STR no alcanzó la API del Sizer: la PC del Sizer está apagada, sin red, o la dirección está mal. | Revisa que la PC del Sizer esté encendida y en la red, y que «Dirección del Sizer» en Configuración sea la correcta. |
| «La suscripción está apagada» | STR no se suscribe y no recibe eventos del Sizer. | No la enciendas desde aquí: copia el diagnóstico y avisa a soporte. Encenderla es una decisión aparte (despliegue.md), y después de restaurar un respaldo no se enciende, porque los packs que recupera se ligarían con bins equivocados (despliegue.md, «Respaldos»). |
| «La suscripción está encendida, pero falta Sizer:CallbackUrl» | STR no sabe a qué dirección pedirle al Sizer que mande los eventos, así que no se suscribe. | Poner en `Sizer__CallbackUrl` la IP de este servidor que alcanza la PC del Sizer (despliegue.md). |
| «…apunta a esta misma máquina…» | La dirección del callback es `localhost`: el Sizer se manda los eventos a sí mismo. | Poner en `Sizer__CallbackUrl` la IP de este servidor que alcanza la PC del Sizer. |
| «El Sizer rechazó la suscripción a …» | El Sizer no aceptó ese nombre de evento. | Copiar el diagnóstico y avisar a soporte. |
| «Suscribiéndose al Sizer: N de M eventos…» | STR se está suscribiendo, con una pausa entre llamadas. Es normal al arrancar, y tarda alrededor de un minuto. | Esperar. Si no termina, copiar el diagnóstico y avisar. |
| «Suscrito, pero no ha llegado ningún evento por el callback…» | Con la línea parada es normal. Con la línea trabajando, el Sizer no alcanza a STR. | Si la línea trabaja, seguir «Si no llegan eventos del Sizer» en despliegue.md. |
| «Los eventos del Sizer solo llegan por la recuperación…» | El callback no llega: los eventos entran con retraso, cada pocos minutos, por la recuperación. No se pierden. | Revisar la red y el firewall entre la PC del Sizer y este servidor (despliegue.md). |
| «Los últimos eventos del Sizer llegaron por la recuperación y no por el callback…» | El callback funcionaba y dejó de llegar. Los eventos siguen entrando por la recuperación, con retraso. | Revisar que la red y el firewall sigan dejando pasar a la PC del Sizer (despliegue.md). |
| «N eventos del Sizer están reintentando» | STR no pudo procesarlos todavía y lo sigue intentando. | Esperar unos minutos. Si no baja, copiar el diagnóstico y avisar. |
| «N eventos del Sizer se abandonaron…» | Agotaron sus intentos. Hoy no se pueden reprocesar desde el dashboard. | Copiar el diagnóstico y avisar a soporte: pueden faltar packs. |

El panel **«Eventos del Sizer»**, en la misma vista, muestra lo que mandó el Sizer tal como llegó y qué hizo STR con
cada evento.

## Recepción

**Un bin quedó en revisión.** El PLC lo detiene y aparece en la vista Operación con el motivo, sin botones. El operador
decide con el botón del panel de Rochin: si presiona continuar, el bin sigue; si no, se rechaza. El PLC le avisa a STR
(ADR 0023).

| Motivo | Qué hacer |
|---|---|
| Código vacío | No se leyó el código («No read»). No presiones continuar: sácalo de la línea a mano. Si se presiona, STR lo registra como rechazado y avisa que hay que sacarlo. |
| Lote no registrado | El lote no existía en STR cuando se leyó. No presiones continuar: sácalo de la línea a mano. Si se presiona y el lote sigue sin registrarse, STR no lo crea: registra el bin como rechazado y avisa que hay que sacarlo. Si alguien registró el lote antes, el bin se libera en él. Si el PLC no recibió la respuesta de STR (ver abajo), el bin entró a la línea y no se saca. |
| Lote ya cerrado | El lote ya terminó. Hoy, continuar reabre el lote: hazlo solo si de verdad sigue ese lote (pregunta E15, sin decidir). |

El monitor de la línea (ADR 0029) pone la acción junto a cada bin detenido, según esta tabla y cómo está el lote en ese
momento: si un supervisor lo registra después, cambia a «Ya está registrado: revísalo y continúa».

Si el panel rechaza un bin que STR había validado (la respuesta de STR no le llegó al PLC), STR lo registra rechazado y
avisa. Una segunda decisión para un bin ya decidido no cambia nada, y también se avisa. Una decisión cuya lectura no ha
llegado se ve en la vista Técnico, «Decisiones del panel sin lectura», hasta que llega; si se queda ahí, esa lectura no
llegó: revisa con la línea qué pasó con el bin.

El aviso de sacar un bin solo vale si el PLC recibió la respuesta `review` de STR y el bin sigue detenido. Si el PLC no
la recibió (STR caído, la red o un `503`), lo trata como STR caído: el operador valida a mano, presiona continuar y el
bin entra a la línea; su lectura va al CSV. Ese bin no se saca, aunque STR haya avisado antes: cuando la lectura vuelve
del CSV, STR lo registra «Liberado a mano (CSV)» y corrige el rechazo. Depende de que el CSV solo guarde bins aceptados
y de que el reenvío traiga `"resent": true` (M5 y M13, por confirmar con el mecatrónico).

Un bin que el operador dejó pasar mientras STR estaba caído llega después, reenviado desde el CSV del PLC. STR lo
registra liberado con el lote de su código, aunque no lo tuviera registrado (lo crea) o ya hubiera cerrado, y sin lote
si fue «No read». No activa el lote: eso lo hace la primera lectura en vivo. Avisa en el dashboard solo de los que no
habría validado. Su fruta ya está empacada: no hay nada que sacar de la
línea. Un lote creado así queda registrado, y las lecturas en vivo de ese código salen válidas después. Esos bins
aparecen como «Liberado a mano (CSV)», y la vista Técnico («Liberadas a mano desde el CSV») y el diagnóstico dicen
cuántos van, en total y en los últimos 30 días: si son muchos, STR o la red se están cayendo seguido.

El aviso del dashboard es momentáneo: solo lo ven las pantallas abiertas, y el siguiente aviso lo reemplaza. Lo que
queda es «Decisiones del panel con motivo», en la vista Técnico y en el diagnóstico: las 20 decisiones más recientes que
STR no aplicó tal como llegaron. Si ahí aparece un bin liberado sin lote registrado, búscalo en la línea y sácalo.

Los lotes se registran en Operación, con el rol Supervisor («Registrar lote»).

**«Simulador» en rojo en la salud.** El Simulador de la línea está encendido (`Simulator__Enabled=true`): lo que mande
se liga con los packs, bins y pesos reales. Si no se está configurando la planta, quita la línea de
`/etc/str/str.env` y reinicia STR (ADR 0026).

**El peso de un bin no aparece, o quedó en otro bin.** Con el contrato provisional es un defecto conocido: el peso va a
la lectura más antigua sin peso de la estación y se salta las que están en revisión. Con un bin en revisión, su peso
puede caer en el siguiente. Un peso que no encontró lectura ya no se pierde: está en «Pesos sin lectura», en la vista
Técnico. Anota los códigos de los bins y la hora, y avisa a soporte. Con el contrato v1 el peso trae el id de su lectura
y queda en su bin (M12).

**«Pesos sin lectura», en la vista Técnico.** Pesos que no quedaron en ningún bin. «Su lectura todavía no llega»: el
PLC mandó el peso antes que la lectura; se liga solo cuando llegue. «Su lectura ya tiene peso»: sería un repesaje (E5),
y no reemplaza al primero. «No había lectura validada o liberada sin peso»: el defecto de arriba.

**«Requests del PLC rechazados», en la vista Técnico.** Lo que el PLC mandó y STR no aceptó, con el motivo: un campo
que falta, un formato que no sirve (`400`) o un id que ya se usó con otro contenido (`409`). Es lo primero que hay que
ver al conectar el PLC. Se guardan en la base, así que siguen ahí después de reiniciar STR (los 1000 más recientes); el
log del servicio guarda todos.

## El PLC

| Lo que dice la tarjeta | Qué pasa | Qué hacer |
|---|---|---|
| «No llega el latido de … desde hace …», en rojo | Esa estación del PLC mandaba latido y dejó de llegar por más de `Plc:HeartbeatTimeoutSeconds`: STR no tiene comunicación con ella. Lo que mande mientras tanto debería quedar en el CSV del PLC (M4). | Revisar la red entre el PLC y STR (cable, switch, la PC con dos redes) y que el PLC siga corriendo. Al volver el latido de esa estación, la tarjeta se pone verde sola. Si la estación ya no existe (un latido de prueba, un nombre que cambió), quítala con «Quitar», junto a su último latido en la tarjeta del PLC: el rojo no caduca solo, para que un PLC sin comunicación toda la noche no amanezca en verde. Quitar una estación real apaga su aviso hasta su siguiente latido. |
| «Todavía no llega ningún evento ni latido del PLC», en gris | Nunca ha llegado un evento del PLC, y ningún latido desde que arrancó STR. | Si la línea trabaja, revisar la comunicación con el PLC. |
| «Recibiendo eventos. Todavía no llega ningún latido…» | Ya llegó algún evento del PLC (la hora del último está abajo), pero ningún latido desde que arrancó STR. Así no se distingue una línea parada de un PLC sin comunicación. Justo después de reiniciar STR se ve así hasta el primer latido. | Si el PLC ya debería mandar latido, revisar con el mecatrónico la dirección y la estación que usa. |
| «N eventos del PLC están reintentando» o «…se abandonaron…» | Como en el Sizer. | Igual que en el Sizer. |

## El ERP

| Lo que dice la tarjeta | Qué pasa | Qué hacer |
|---|---|---|
| «N envíos a … están fallando y se reintentan. Último error: …» | El ERP no recibe. STR guarda los envíos y reintenta cada vez más espaciado, hasta cada 10 minutos. No se pierden. Un envío puede llegar dos veces si la base falla justo después de mandarlo; cada uno lleva su clave de idempotencia para que el ERP descarte el repetido, y si el ERP lo hace está pendiente (E10, E11). | Revisar que el ERP esté disponible. Si el error sigue, copiar el diagnóstico y avisar. |
| «N envíos en cola…» | Hay envíos esperando turno. | Nada, si baja solo. |

Hoy el único destino es `log`: los envíos se escriben en el log del servidor; el adaptador real depende de E10.

## La base de datos

**«Base de datos: falla. No responde: …».** STR sigue arrancado, pero no puede guardar lo que llega. Revisar el servicio
de PostgreSQL en el servidor (despliegue.md, «Si arranca pero no guarda nada»). Mientras tanto, la tarjeta de
«Cuándo no estuvo corriendo STR» dice que no se pudo consultar.

## El respaldo

| Lo que dice la tarjeta | Qué pasa | Qué hacer |
|---|---|---|
| «El último respaldo es de hace … h…», en rojo | El respaldo de anoche no se hizo: no hay uno de las últimas 26 h (`Backup:MaxAgeHours`). | Ver por qué con `journalctl -u str-backup` (despliegue.md, «Respaldos») y hacer uno a mano con `sudo systemctl start str-backup.service`. Si no se arregla, avisar a soporte: sin respaldo, una falla del disco se lleva el historial. |
| «El último respaldo tiene fecha … en el futuro…», en rojo | El reloj del servidor estuvo adelantado cuando se hizo ese respaldo. Ese archivo siempre sería el más nuevo, así que taparía un respaldo que deje de hacerse. | Corregir el reloj del servidor (`timedatectl` dice si se sincroniza) y avisar a soporte: la hora también importa en la trazabilidad. Con el reloj bien, hacer uno a mano con `sudo systemctl start str-backup.service` y mover el archivo con fecha futura fuera de la carpeta. |
| «No se puede leer …: la carpeta no existe», en rojo | `Backup__Directory` en `/etc/str/str.env` apunta a una carpeta que no está: mal escrita, o nunca se creó. | Revisar esa línea (lo normal es `/var/backups/str`) y reiniciar STR. Si la carpeta nunca se creó: `sudo install -d -o postgres -g str -m 750 /var/backups/str` (despliegue.md, sección 2). |
| «No se puede leer …: STR no tiene permiso para leerla…», en rojo | La carpeta existe, pero no es del grupo `str`: pasa en una instalación de antes del respaldo visible. | `sudo chgrp str /var/backups/str` (despliegue.md, sección 4). |
| «Todavía no hay ningún respaldo…», en amarillo | Recién instalado: el primero se hace a las 02:30. | Nada, o uno a mano con `sudo systemctl start str-backup.service`. |
| «No se vigila: Backup:Directory está vacío», en gris | Falta la línea `Backup__Directory` en `/etc/str/str.env`. | Agregarla (despliegue.md, sección 4) y reiniciar STR. |

## El certificado HTTPS

| Lo que dice la tarjeta | Qué pasa | Qué hacer |
|---|---|---|
| «El certificado vence en N días…», en amarillo | Falta un mes o menos para que venza. Vencido, los navegadores rechazan el dashboard. | Reemitirlo con `deploy/certificados.sh servidor` y la llave de la autoridad, que está fuera del servidor (despliegue.md, «Certificado HTTPS»). Reiniciar STR después: la tarjeta lee el archivo y se pone en verde aunque STR siga sirviendo el viejo hasta reiniciar. Para comprobar el que se sirve: `echo \| openssl s_client -connect <ip>:443 2>/dev/null \| openssl x509 -noout -enddate`. |
| «El certificado venció…», en rojo | Los navegadores muestran una advertencia y no deberían entrar. El PLC y el Sizer siguen por HTTP en el 5080. | Lo mismo, ya. No aceptar la advertencia del navegador. |
| «No se puede leer …», en rojo | STR arrancó, pero el archivo del certificado ya no se puede leer (lo movieron o le cambiaron permisos). Al siguiente reinicio, STR no arrancará. | Revisar `/etc/str/tls` (dueño `root:str`, permisos 640) o reemitirlo. |
| «No se usa HTTPS.», en gris | `str.env` no configura HTTPS: STR va solo por HTTP. | Configurarlo (despliegue.md, sección 4, «Desde HTTPS con autoridad propia»). |

**El navegador muestra una advertencia de seguridad al abrir STR.** No la aceptes. Si es un dispositivo nuevo, falta
instalarle la autoridad de la planta (despliegue.md, «Certificado HTTPS»). Si antes entraba sin advertencia, revisa la
tarjeta «Certificado» desde otro dispositivo, o si cambió la IP del servidor: el certificado lleva la IP.

**STR no arranca después de configurar HTTPS.** `journalctl -u str-api -n 30` dice qué archivo falta o no se puede
leer. Normalmente es `/etc/str/tls/str.crt` o `str.key`: emítelo con `deploy/certificados.sh servidor`.

## Usuarios y sesión

**«Usuario o contraseña incorrectos.»** STR no dice cuál de los dos está mal, a propósito. Tras 5 intentos fallidos
seguidos el usuario queda bloqueado 15 minutos y el mensaje lo dice con la hora. Un administrador ve el bloqueo en la
vista Usuarios; darle una contraseña temporal lo desbloquea.

**«Demasiados intentos. Espera un minuto.»** Desde un mismo dispositivo se puede intentar entrar 10 veces por minuto,
con cualquier usuario.

**Olvidé mi contraseña.** Un administrador te da una temporal en la vista Usuarios («Contraseña temporal»); al entrar,
STR pide cambiarla. Si el que la olvidó es el único administrador, en el servidor:
`sudo /opt/str/deploy/admin.sh restablecer <usuario>`.

**«Tu sesión se cerró. Vuelve a entrar.»** Pasaron 30 minutos sin que la persona usara el dashboard (los refrescos
automáticos no cuentan), 12 horas desde que entró, cambió su contraseña en otro lado, o un administrador la desactivó o
le dio una temporal. Es lo esperado: vuelve a entrar. Reiniciar o actualizar STR no cierra las sesiones.

**Una sección de Técnico ya no está donde estaba.** Las listas vacías («Pesos sin lectura», «Requests del PLC
rechazados»…) se juntan abajo, en «Sin nada que revisar». La que tiene algo sale completa, arriba de esa.

**En el teléfono solo se ven 5 renglones.** Cada tabla muestra ahí los 5 primeros, como tarjetas; «Ver los …», abajo de
la tabla, muestra los demás.

**No veo una pestaña.** Cada rol ve lo suyo (ADR 0022): por ejemplo, Técnico solo Soporte y Admin. Un administrador
cambia los roles en la vista Usuarios; aplica en la siguiente acción, sin volver a entrar. Una pestaña nueva aparece
al recargar la página.

**Un bin de un lote nuevo se queda en revisión.** El lote no está registrado. Un supervisor lo registra en Operación,
en «Registrar lote», con el código tal como viene en la etiqueta; STR valida los bins que lleguen después. El que ya
está detenido se libera con el botón del panel de Rochin (ADR 0023). Si el lote ya existía y está cerrado, el panel lo
dice y sus bins siguen en revisión: liberar uno reabre el lote, y qué hacer con ellos está sin decidir (E15).

**Una pantalla de la línea muestra el inicio de sesión.** Pasaron 30 días desde que se registró, o la revocaron. Un
administrador entra en esa PC con su usuario y, en Usuarios, «Pantallas de la planta», usa «Registrar este navegador»;
si estaba revocada, da de alta otra con otro nombre (por ejemplo «Recepción 1 (2)»): el nombre de una revocada no se
reutiliza, para que la bitácora no confunda las dos. Que alguien entre con su propio usuario en esa PC deja abierta su sesión, con sus
permisos, a quien pase: para eso están las pantallas (ADR 0024).

**Un monitor de la línea dice «Sin conexión».** No alcanza a STR, y lo que muestra puede ser viejo: la línea se revisa a
simple vista mientras tanto. Vuelve solo. Si no, revisa la red de esa PC y que el servicio esté corriendo.

**Una pantalla que ya no se usa, o una PC que se perdió.** En Usuarios, «Pantallas de la planta», «Revocar»: sale en
su siguiente consulta y deja de recibir el tiempo real. No se borra; la bitácora sigue diciendo cuál fue.

**«Callback del Sizer con una clave equivocada» en el log.** Algo mandó a la ruta del callback con una clave que no es
la de `Sizer__CallbackUrl`. No se guardó; lo que el Sizer haya mandado lo trae la recuperación (ADR 0017 y 0025). Si
empezó después de cambiar la clave y sigue tras reiniciar STR, lo más probable es una suscripción vieja que el Sizer
conservó porque el `UnSubscribe` del apagado no se completó: STR no la puede quitar solo, y esperar no la corrige
(sin verificar cómo se comporta el Sizer; ADR 0025). Si no se cambió la clave, es un equipo que no es el Sizer: la IP
viene en la línea del log.

**«Clave del callback: no se pudo leer de la URL».** `Sizer__CallbackUrl` no termina en
`/integrations/sizer/events/<clave>` (otra ruta, un prefijo, un error de captura): STR rechaza el callback hasta
corregirla, y los eventos solo entran por la recuperación (ADR 0025).

**«Clave del callback: corta», en Configuración, y el Sizer en rojo con «STR rechaza cada callback».** La clave de `Sizer__CallbackUrl` tiene menos de 24 caracteres, o
quedó el marcador `CLAVE` de la plantilla: STR rechaza el callback y los eventos solo entran por la recuperación.
Cámbiala por una de `openssl rand -hex 24` y reinicia STR (ADR 0025).

**«Clave del callback: sin clave», en Configuración de la vista Técnico.** `Sizer__CallbackUrl` termina en
`/integrations/sizer/events`: cualquiera en la red puede mandar eventos del Sizer. Agrega una clave al final
(`openssl rand -hex 24`) y reinicia STR (ADR 0025).

**Alguien dejó la planta.** Desactívalo en la vista Usuarios: su sesión se cierra en su siguiente consulta y ya no
puede entrar. Su conexión en tiempo real se cierra en cuanto se confirma el cambio, y su pantalla vuelve sola al inicio
de sesión.
No se borra: la bitácora conserva lo que hizo. No se puede desactivar al último administrador activo.

**¿Quién liberó este bin?** Un bin se libera o se rechaza con el botón del panel de Rochin (ADR 0023), no desde STR:
quién lo decidió queda en el bin, con el operador que mande el PLC o «panel del PLC», y se ve en Operación y en
Trazabilidad. La decisión tal como llegó queda en `reception_decisions`. La Bitácora no la registra.

**¿Quién hizo algo en STR?** La vista Bitácora, para Calidad, Dueños y Admin: inicios de sesión, contraseñas, lotes
registrados, cambios de usuarios y cambios del tema, con filtros por usuario, acción y fechas. STR no tiene forma de cambiar ni borrar
una entrada, y la base rechaza `UPDATE` y `DELETE` sobre la tabla. Quien tenga acceso de administrador a PostgreSQL sí
podría vaciarla: protege esa contraseña.

**Los kilos del Resumen no son los que se esperaban.** Suma los bins que entraron a la línea ese día; uno en revisión,
rechazado o sin peso no suma, y la tarjeta dice cuántos no tienen peso. Lo empacado es lo que pesó el Sizer, contado
cuando STR lo recibió: un pack recuperado después de una caída cuenta el día en que se recuperó. Si STR no corrió en parte
del día, el Resumen lo avisa. El detalle de cada lote está en Trazabilidad, con los mismos totales (ADR 0030).

**Un bin de salida dice «sin ERP conectado».** Cuando se completó, STR no tenía un ERP a dónde mandarlo y solo lo escribió
en su log. Es lo normal mientras no se defina el destino (E10), y no hay nada que hacer en la línea. Al conectar el ERP,
STR manda los bins nuevos; los de antes se quedan así, y si hay que pasarlos es una decisión aparte.

**El dashboard cambió de colores.** Un dueño eligió otro tema en su vista «Apariencia», y se aplica a toda la planta
(ADR 0028). La Bitácora dice quién y cuándo, con la acción «Cambió el tema de la planta». Verde, ámbar y rojo quieren
decir lo mismo en todos los temas.

**Sospecho que alguien usa mi sesión.** Cambia tu contraseña (menú con tu nombre): las demás sesiones con la contraseña
anterior se cierran. Un administrador logra lo mismo dándote una contraseña temporal.

## STR

**Hay huecos en «Cuándo no estuvo corriendo STR».** En esos periodos STR estuvo detenido o caído. Lo que mandó el PLC
mientras tanto pudo no llegar (M4). La trazabilidad de un lote que estuvo en la línea en ese periodo lo avisa.

Si hubo fruta en la línea durante el hueco, **no es algo que se arregle solo**: copia el diagnóstico y avisa a soporte
con los bins de salida de ese periodo. Al volver, STR recupera los `PackComplete` del Sizer, pero si el PLC no reenvió
los bins de salida, esos packs quedan sin bin, y el siguiente bin real de cada salida se liga con el pack más antiguo
sin bin: el equivocado, también en lo que va al ERP. Es el mismo problema de restaurar un respaldo (despliegue.md,
«Respaldos»).

**La pestaña Técnico tiene «!» o el dashboard dice «Revisa que la API de STR esté corriendo».** El dashboard no alcanza
la API. Recarga la página. Si sigue, revisa que el servicio esté corriendo (despliegue.md, «Si no arranca»).
