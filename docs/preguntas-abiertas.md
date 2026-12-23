# Preguntas abiertas y respuestas de la planta

Las respuestas se copian textuales, con fecha y quién respondió. No resolver por cuenta propia lo que sigue abierto.

## Abiertas

### Para el mecatrónico (PLC Rochin)

Respondió el 11 y el 19 de diciembre de 2026 (abajo, en «Respondidas»). M2, M3, M4, M7, M8, M10 y M11 quedaron
cerradas; lo que sigue es lo que falta de las demás y lo que salió de la junta del 19.

| # | Pregunta | Por qué importa |
|---|---|---|
| M1 | ¿Qué modelo de Allen-Bradley es? ¿El SCADA corre en la misma PC que el servidor de STR? | Define el adaptador si se usa Modbus, y qué comparte el servidor de STR. |
| M5 | Si el lote no es válido, ¿qué espera el PLC en la respuesta: `review` u otro valor? ¿El peso llega siempre después de la validación? (Pendiente de definir por la posición de la cámara.) | El PLC ya confirmó `valid` para soltar el bin. El orden entre validación y peso decide si el peso de un bin puede caer en otro. |
| M6 | La salida que el PLC manda con el bin de salida, ¿usa la misma numeración que las salidas del Sizer? | Si no, STR necesita una tabla de equivalencias en la configuración para ligar el bin con el pack de su salida. |
| M9 | ¿Nos pueden dar el mapa de registros o un PLC de pruebas? (Por definir.) | Para probar contra el PLC real antes de la instalación. |
| M12 | Los estados de la recepción de [integraciones/plc-estados.md](integraciones/plc-estados.md): falta el cambio de lote (cambios 8 a 10). Cuando llega el primer bin de otro lote, ¿el PLC puede detenerlo hasta que el operador confirme? ¿Necesita una señal para soltarlo? | Evita cambiar de lote por una lectura equivocada. Lo del encargado es E16. |
| M13 | En una emergencia con STR caído, el operador libera con el botón y el bin aceptado va al CSV. Al reenviarlo, ¿trae siempre `"resent": true`? | Es la marca de «validado a mano»: con ella STR registra el bin como liberado, con el lote que trae (decisión del 22 de diciembre, ADR 0023). Sin ella, STR la vuelve a validar, y si el lote no está registrado o ya cambió, el bin queda en revisión aunque la fruta ya pasó. |
| M14 | Con STR funcionando, el operador decide con el botón un bin en revisión (decisión del 19 de diciembre). ¿Qué datos manda el PLC a STR con esa decisión: liberado o rechazado, el id de la lectura, quién lo decidió? ¿Puede mandarla con la estación de la lectura y no la del panel? ¿La manda siempre que ya mandó la lectura, también un rechazo, y la guarda en el CSV si STR no responde? | STR registra la decisión en lugar de tomarla. Ver la [ADR 0023](decisiones/0023-liberacion-con-el-boton-del-plc.md). |
| M16 | Un bin que STR no pudo procesar (`failed`) se saca a mano, porque la línea no tiene relectura. ¿Cómo vuelve a entrar después? ¿Vuelve a pasar por el lector, con un id nuevo? | Si entra sin pasar por el lector, la fruta queda sin bin de entrada en STR. |
| M17 | Si no pudo pesar, el PLC manda un número aleatorio. ¿Puede mandar el peso vacío o una marca de error? ¿El texto exacto de una lectura fallida es «No read»? | Un número inventado se registraría como el peso real del bin y llegaría al ERP. |
| M15 | Con HTTPS, ¿se puede instalar la autoridad de la planta en el equipo que manda los requests (PLC o SCADA)? ¿Puede mandar un encabezado con una clave, por ejemplo `X-STR-Key`? | Para que STR acepte solo al PLC (fase de claves de equipos). |

### Para el encargado

| # | Pregunta | Por qué importa |
|---|---|---|
| E1 | ¿El lote se valida contra el lote asignado al Sizer o contra el ERP? ¿Quién lo decide y para cuándo? | Hoy se valida contra lotes registrados en STR. |
| E4 | ¿Los bins de entrada traen código único por bin, o solo el código de lote? | Hoy una lectura equivale a un bin. Con código por bin, el peso se podría ligar a su propia lectura. |
| E5 | ¿Se permite repesar un bin? ¿El segundo peso reemplaza al primero? | Distinguir repesaje de duplicado. |
| E6 | ¿Los bins se reutilizan con el mismo código? | Si sí, el código solo no puede ser único. |
| E7 | ¿Se permite dejar pasar un bin y capturar su peso después? | Respuesta 8 lo deja "por valorar". |
| E8 | ¿Quién crea los lotes en el Sizer: el operador o STR? | Define si STR usa `AddBatch`/`ChangeBatch`, y qué hacer con un evento cuando el Sizer no responde (pendiente de diseño, README «Pendientes»). |
| E9 | ¿En qué campo del lote del Sizer va el código del ERP? | Hoy va en `Name`. |
| E10 | ¿El ERP de destino es SAP, Oracle o ambos? ¿Cómo recibe los datos y qué campos pide? | Define los adaptadores de ERP. |
| E11 | ¿SAP acepta una clave de idempotencia? | Evitar duplicados en el destino. |
| E12 | ¿Qué hace la línea si STR está caído? ¿Hace falta un servidor de respaldo? | Disponibilidad. También define qué hacer con un evento que no se pudo procesar y si la API debe arrancar cuando la base no responde. |
| E13 | ¿Cuáles salidas del Sizer llenan bins y cuáles no entran en la etapa 1? | Hoy es configuración (`BinOutletIds`). |
| E14 | ¿El 15 de marzo es solo la etapa 1? ¿La etapa 2 tiene fecha? | Alcance. |
| E15 | Un bin de un lote que ya se cerró: ¿se rechaza y se pasa a mano, o se reabre el lote? | Hoy, liberarlo reabre el lote, y con `ActivateBatchesInSizer` encendida lo activa en el Sizer y desplaza al lote que corre (README «Pendientes»). Propuesta: no reabrir en silencio, sino rechazarlo o pedir una confirmación explícita. |
| E16 | Cuando llega el primer bin de otro lote, ¿el operador confirma el cambio antes de que STR cambie de lote? ¿En qué pantalla? | Evita cambiar de lote por una lectura equivocada. Se cruza con E2, E8 y el cambio 8 de [integraciones/plc-estados.md](integraciones/plc-estados.md). |
| E17 | ¿El ERP puede dar los lotes del día con productor, huerta, variedad y cuántos bins se esperan? | STR mostraría el avance de cada lote y avisaría cuando uno recibe más bins de los esperados, que suele ser un lote equivocado. También reemplazaría el registro manual de lotes, que hoy se hace en Operación con el rol Supervisor (E1). |

### Para el cliente

| # | Pregunta |
|---|---|
| C1 | Campos exactos del código que se lee en recepción (lote, día y qué más). |

### Para TOMRA o por verificar con el simulador

| # | Pregunta |
|---|---|
| T2 | Si `from` y `to` de `GetEvents` son inclusivos. La prueba del 3 de diciembre indica que sí, pero por inferencia: falta una llamada directa. |

T1, T3 y T4 se respondieron con el simulador (abajo, «3 de diciembre de 2026»).

## Respondidas

### 17 de diciembre de 2026 — Equipo de desarrollo (diseño de seguridad)

**E3. ¿Los operadores inician sesión con usuario propio?**
Sí. Cada persona tiene su usuario en STR (no hay dominio de Windows). Los roles: operadores, supervisores, calidad,
dueños, soporte y administradores. Los operadores no tienen gafete, así que en la estación de línea se identifican
con un PIN; eso llega en la fase de la estación. Diseño en `superpowers/specs/2026-12-17-seguridad-design.md`;
decisión en [ADR 0022](decisiones/0022-usuarios-y-roles.md).

### 23 de noviembre de 2026 — Encargado

**¿Qué es CPC en "comunicación a través de CPC"?**
Fue un error de dedo; en realidad era PLC Rochin.

**¿Qué es el "pack printing AP"?**
Es una aplicación que se va a utilizar en la segunda etapa del proyecto. Sirve para la impresión de las etiquetas para las cajas.

**4. El código que se lee en recepción, ¿identifica el lote, el bin o ambos? ¿Quién lo genera?**
> Lote, dia, etc, esa informacion se la voy a solicitar al cliente, para confirmar que informacion vas extrar. PEro principalmente el lote, porque con esa informacion validas que esta entrando el lote correcto.

**5. ¿Contra qué debe validar STR el lote? ¿Qué pasa si no es válido?**
> Puede haber dos manera A) Se descarga los lotes a correr al Sizer y se valida con el lote asignado al Sizer , B) lo valida con el lote definido en ERP. Si no es valido, existen dos posibilidades : a) se Rechaza (re reazali un proceso de sacar el bin de manera manual, b)Fue un falta positivo y de con una validacion visual y con un boton en un panatlla de deja pasar el bin

**6. ¿Los bins de salida ya traen código desde vacíos? ¿Cómo se sabe qué salida del Sizer llenó cada bin?**
> Si , ya lo traen , todos los bins traes su codigo unico. La AP Sizer, te va indicar que esta asignado a cada salida.

**7. ¿El peso es bruto o neto? ¿De dónde sale la tara?**
> El peso en neto , la parte de Automatizacion se encarga de tarar el sistema mecanico/electronico, y te va entregar un el peso ya neto.

**8. Si falla una lectura de código o un pesaje, ¿se detiene la línea o se captura manualmente?**
> tenemos opciones para que no pare el proceso. A)Ya sea dar revesar a los transportadores y recalibrar el tren de pesado. B) dejar pasar el bin y cargarle el peso de manera manual , con una bascula enpiso, etc , tenemos que valorarlo

### 24 y 25 de noviembre de 2026 — Equipo de desarrollo

- La licencia de API del Sizer, para uso y para pruebas, ya se tiene.
- El Sizer es versión 14. El simulador ya corre y estará en la misma red que STR.
- El Sizer de la planta aún no está instalado ni configurado; eso es hasta el final. Primero se simula el flujo.
- STR es backend con integraciones, dashboard de monitoreo y consultas de trazabilidad.
  .NET con PostgreSQL sobre Linux en planta. Una planta, varias configuraciones. Entrega el 15 de marzo.
- El frontend es React con SignalR.

### 3 de diciembre de 2026 — Prueba con el simulador del Sizer

Resumen propio de lo que se vio; detalle y payloads en
[pruebas/2026-12-03-simulador-sizer](pruebas/2026-12-03-simulador-sizer/README.md).

- **T1.** Cada evento llega como `{Id, EventName, EventTime, EventArgs}`, con `EventArgs` como mapa de textos. A veces
  vienen varios eventos en un solo POST. El parser de STR los reconoció todos: ninguna fila `unparsed`.
- **T3.** Volver a suscribirse con el mismo `callbackUri` no duplicó las entregas. Solo se vio con `PackComplete`.
- **T4.** `ChangeBatch` con solo `Name` y `AvoidLayoutChange = true` fue aceptado y respondió el id del lote nuevo.
  El `BatchChange` siguiente trajo ese mismo id.

### 11 de diciembre de 2026 — Mecatrónico

Junta del 11 de diciembre. Preguntas M1 a M11; M12 (los estados de la recepción) quedó sin responder.

**M1. ¿Qué marca y modelo de PLC es, y con qué protocolo hablará con STR: OPC UA, Modbus TCP, MQTT u otro?**
> API REST y como segunda opcion Modbus TCP.

**M2. ¿El PLC manda los eventos por su cuenta, o STR tiene que consultarlo?**
> PLC va consultar STR tiene que tener API para que PLC le mande los request.

**M3. ¿Puede mandar un número consecutivo en cada evento?**
> Id único en cada request

**M4. Si STR no responde, ¿el PLC guarda los eventos y los reenvía, o se pierden?**
> Si, en un archivo CSV

**M5. ¿El PLC detiene el bin hasta que STR valida el lote? Si es así, ¿en cuánto tiempo tiene que responder STR?**
> Si, 5 segundos.

**M6. En la salida, ¿el PLC manda la salida del Sizer junto con el código del bin?**
> Solo te mandaría el código del bin (PLC) y Toca a STR cachar Pack complete.

**M7. El aviso de pack completo, ¿lo recibe el PLC, STR o ambos? ¿El Sizer se lo puede mandar al PLC por Modbus?**
> Lo recibe STR.

**M8. ¿Qué señales se intercambian el Sizer y el PLC en los bin fillers, como «bin listo» o «bin lleno»?**
> no le compete a STR

**M9. ¿Nos puede dar un PLC de pruebas o el mapa de registros?**
> PC que tenga dos conexiones de red independientes. conexión trazabilidad y otra para PLC
> Route 200

**M10. ¿El PLC puede mandar un latido cada cierto tiempo, aunque no pasen bins?**
> Si , por api rest

**M11. Si STR cae, ¿el PLC puede seguir trabajando sin STR y avisar cuándo entra y sale de ese modo?**
> En un caso de emergencia, se podría.

### 19 de diciembre de 2026 — Mecatrónico

Junta del 19 de diciembre. Respuestas como las anotó el equipo de desarrollo durante la junta.

**M1. ¿Qué marca y modelo es el PLC?**
> La PC tendría SCADA y el PLC sería Allen-Bradley

**M3. El id único de cada request: ¿consecutivo o GUID? ¿Único por estación o en todo el PLC? ¿Se reinicia?**
> Numero consecutivo int. Un Id unico para todos, y vamos a identificar la estación por el cuerpo del json. Se mantiene siempre.

**M4. Lo que guarda en el CSV: ¿lo reenvía solo? ¿Con el mismo id y en el mismo orden?**
> Se reenvia en automatico a través del endpoint que STR va a proveer y deberá ser idempotente. Si [mismo id y mismo orden].

**M5. ¿Qué espera en la respuesta? ¿Qué hace si STR no responde en 5 s? ¿Cómo se entera de una liberación? ¿El peso llega después de la validación?**
> valid
>
> Se detiene, se valida si es el lote correcto de manera manual, PLC va a verificar si es posible conectar pack complete al PLC. (No validado aun).
>
> Se entera por qué el botón de continuar está conectado al PLC, si no presiona el botón el BIN se rechaza. Se guarda en bitacora en archivo CSV solo cuando el bin fue aceptado, los rechazados no se guardan en bitácora.
>
> Está pendiente a definir por la posición de la cámara.

Aclaración en la misma junta: el botón solo se usa en una emergencia con STR caído; mientras STR funcione, el PLC le
manda los datos de manera normal.

**M6. En la salida, ¿manda también la estación o el lector?**
> El mandará el BIN y la salida en el JSON.

**M9. La PC con dos redes, ¿es para pruebas o también el servidor? ¿Qué es «Route 200»? ¿Mapa de registros o PLC de pruebas?**
> Será en ambos. Es una VPN para hacer conexión con el PLC esto va en la red del PLC nada más. Por definir.

**M10. El latido: ¿cada cuánto, con qué datos, uno por estación o por PLC?**
> Se mandará uno por estación y solo se mandará la estación. Cada 10 segundos.

**M11. ¿Quién decide el modo sin STR? ¿El PLC puede avisar cuándo entra y sale?**
> El supervisor. Con el latido el sabrá cuando guardar en el CSV o mandar el request.

**M12. ¿Qué manda si no pudo leer o pesar? ¿Hay relectura o repesaje? ¿El peso puede traer el id de su lectura?**
> Manda en el json en la propiedad del codigo "No read". [Reversa y relectura:] No.
>
> Siempre debe pesar pero si no pesa manda un número aleatorio (esto nunca ha sucedido). [Repesaje o peso a mano:] No.
>
> No viene pero se acordó que se puede agregar.

**Seguridad de los equipos: ¿encabezado con clave? ¿HTTPS?**
> usaremos HTTPS.

**Decisión del usuario y del mecatrónico (E2).** Un bin en revisión se libera o se rechaza siempre con el botón físico
del PLC, con STR funcionando o caído. El PLC le manda a STR la decisión con el id de la lectura, y STR solo la
registra. La pantalla de liberación es el panel de Rochin, no STR ([ADR 0023](decisiones/0023-liberacion-con-el-boton-del-plc.md)).

### 22 de diciembre de 2026 — Usuario

Decisiones sobre la liberación con el botón ([ADR 0023](decisiones/0023-liberacion-con-el-boton-del-plc.md)):
- Un bin liberado que no tenga lote registrado, también uno «No read» (E18), se saca de la línea a mano. STR lo
  registra como rechazado y no crea el lote.
- Un rechazo del panel sobre un bin que STR había validado se registra como rechazado.
- No hace falta registrar el periodo sin STR cuando lo que falla es la red entre el PLC y STR.
- Las decisiones que esperan su lectura se muestran en la vista Técnico y en el diagnóstico.
- Lo que llega del CSV se registra como lo manda el PLC: «Si STR está caído y llega un bin no read o de un lote que STR
  no tiene registrado y el operador lo dejó pasar porque él validó que fuera un BIN válido y lo deja continuar, entonces
  el bin entra a la línea y su fruta se empaca, cuando STR vuelve el PLC reenvía esa lectura desde el CSV y se debe
  registrar la información que el PLC nos mande.»
- Esas lecturas llevan un estado propio: «Para este caso en particular donde STR cree desde el CSV las lecturas sí
  debemos de tratar esos datos con un estado en particular, para tener bien identificadas esas lecturas y ver si son
  comunes o muy esporádicas.»

## Lo que la API del Sizer sí respondió

Ver [integraciones/sizer.md](integraciones/sizer.md). En resumen: campos del `PackComplete`, forma de los eventos,
cómo se activan los lotes y que ningún endpoint relaciona un bin físico con un pack.
