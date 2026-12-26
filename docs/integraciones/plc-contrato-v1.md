# Contrato STR–PLC, versión 1 (propuesta)

**Estado: propuesta, revisada con el mecatrónico el 19 de diciembre de 2026.** Sale de sus respuestas del 11 y del 19
de diciembre ([preguntas-abiertas.md](../preguntas-abiertas.md)), del [ADR 0019](../decisiones/0019-contrato-plc-v1.md)
y del [ADR 0023](../decisiones/0023-liberacion-con-el-boton-del-plc.md) (la liberación con el botón del PLC). De esta
versión, STR ya recibe todo: la lectura (1), la decisión del operador y la consulta del estado (2), el peso (3), el bin de
salida con su salida (4) y el latido (6), y deja a la vista cada request rechazado. El modo sin STR (5) no necesita
endpoint. El simulador del dashboard manda la lectura y el peso por
este contrato, con las estaciones `simulador` y `simulador-salida`, incluida la decisión del botón. No manda latido:
una estación de prueba que lo deja de mandar pone al PLC en rojo hasta quitarla en la vista Técnico (6). Lo marcado **Por
confirmar** es lo que falta acordar: si el mecatrónico cambia algo, solo cambia el proyecto `Str.Integrations.Plc`.

Para probarlo contra STR antes de programar el PLC, con los requests listos para copiar:
[guion de prueba](../pruebas/guion-plc-v1.md).

## Cómo se habla

- **El PLC llama a STR.** STR expone una API REST con JSON, y el PLC manda un request por cada cosa que pasa en la
  línea. STR nunca llama al PLC (respuesta a M2).
- **Dirección:** hoy `http://<IP de STR en la red del PLC>:5080/integrations/plc/v1/...`. El servidor de STR tiene una
  conexión a la red de trazabilidad y otra a la del PLC, en pruebas y en planta (M9); escucha en las dos. «Route 200»
  es una VPN para conectarse con el PLC y va solo en la red del PLC.
- **HTTPS (19 de diciembre):** el PLC hablará con STR por HTTPS, con el certificado de la autoridad propia de la
  planta ([ADR 0021](../decisiones/0021-https-con-autoridad-propia.md)). **Por confirmar (M15):** que se pueda
  instalar esa autoridad en el equipo que manda los requests, y que pueda mandar un encabezado con una clave.
- **`requestId` y `station`** llevan de 1 a 64 caracteres: letras sin acentos, números, punto, guion o guion bajo
  (`R-000123`, `recepcion-1`). Sin `:`, porque STR guarda cada request con la clave `v1:estación:requestId`.
- **Cada request lleva un `requestId` único** (M3). Es un consecutivo entero, uno solo para todo el PLC (la estación va
  en el cuerpo), y no se reinicia nunca (19 de diciembre). Si el PLC manda dos veces el mismo `requestId` desde la
  misma estación, STR no lo procesa otra vez y responde lo mismo que la primera vez. Por eso un reenvío nunca duplica
  nada. El `requestId` puede ir como número (`123`) o como texto (`"123"`): STR los toma como el mismo.
- **Un `requestId` repetido tiene que traer el mismo contenido.** STR compara el request repetido con el que guardó,
  sin contar `resent`. Si es igual, es un reenvío. Si cambia algo, por ejemplo `occurredAt` o el código, no es un
  reenvío sino un id usado dos veces: STR responde `409`, no procesa nada y lo marca en la vista Técnico. Así un id
  repetido nunca suelta un bin con la decisión de otro. Como el id no se reinicia, esto solo pasa por un error de
  programación.
- **`station`** dice qué lector o equipo manda el request (por ejemplo `recepcion-1` o `binfiller-3`). La lista de
  estaciones se acuerda con el mecatrónico y se configura en STR.
- **`occurredAt`** es la hora del evento en el PLC, en ISO 8601 con zona (`2026-12-11T08:15:30-07:00`). Es obligatoria
  en todo request con `requestId`: con ella se distingue un reenvío de un id usado dos veces. Sin zona, STR responde
  `400`: la tomaría como hora del servidor y la lectura quedaría corrida.
- **Pesos** en kilogramos netos, como número (`381.2`).
- Si STR no responde, el PLC guarda el request en su CSV y lo reenvía en automático, con el mismo `requestId` y en el
  mismo orden (M4, 19 de diciembre). El PLC sabe si STR responde por el latido (6): con STR caído guarda en el CSV, y
  si no, manda el request. Una lectura solo va al CSV si el operador acepta el bin; un bin rechazado no se guarda
  (respuesta del mecatrónico a M5, 19 de diciembre). **Por confirmar:** que el reenvío lleve `"resent": true`.

### Respuestas y errores

| Código | Quiere decir | Qué hace el PLC |
|---|---|---|
| `200` | STR lo guardó y, si aplica, ya decidió. | Sigue. |
| `202` | STR lo guardó, pero no alcanzó a decidir a tiempo. | Deja el bin detenido y consulta el estado ([2](#estado-de-una-lectura)). |
| `400` | El request está mal formado: falta un campo o un valor no sirve. El cuerpo dice cuál. STR no guardó nada. | No lo reenvía igual: es un error de programación. Si era una lectura, no suelta el bin y lo trata como `failed` (sección 2, «Estado de una lectura»). |
| `409` | El `requestId` ya se usó con otro contenido. STR no procesó nada. | Igual que con `400`, y no consulta el estado: ese `requestId` es de otra lectura, y la consulta daría el estado de aquella. |
| `413` | El cuerpo pasa de 64 KB. STR no guardó nada y lo anota en su log y en la vista Técnico, como un `400`. | Igual que con `400`: reenviarlo no lo arregla. |
| `503`, error de red o sin respuesta | STR no pudo guardarlo. | Lo guarda en el CSV y lo reenvía con el mismo `requestId`. Una lectura, solo si el operador acepta el bin; si lo rechaza, no la guarda (M5). |

Toda respuesta de error trae `{ "error": "…" }` en español. STR deja en su log y en la vista Técnico cada request
rechazado con `400` o `409`, con su estación, su `requestId` y el motivo, para que un peso o una lectura rechazados no
se pierdan sin rastro. Los guarda en la base (`rejected_requests`, los 1000 más recientes): siguen ahí después de
reiniciar STR. Si la base no responde, el PLC recibe su respuesta igual y el rechazo queda solo en el log.

## 1. Lectura de lote en recepción

**Ya está en STR.** El PLC detiene el bin, lee el código y le pregunta a STR si puede seguir. STR responde en menos de
5 segundos (M5): espera hasta 3 s (`Plc:DecisionWaitMilliseconds`) a que se procese la lectura, y si no alcanza
responde `202`. Con hasta 8 estaciones mandando de una lectura a la vez respondió en unos 0.1 s; cuándo responde `202`
está en la [prueba de carga](../pruebas/2026-12-14-carga-plc-v1.md).

`POST /integrations/plc/v1/reception/reads`

```json
{
  "requestId": "R-000123",
  "station": "recepcion-1",
  "lotCode": "L-2026-1201",
  "occurredAt": "2026-12-11T08:15:30-07:00"
}
```

| Campo | Obligatorio | Notas |
|---|---|---|
| `requestId` | sí | Único por estación. |
| `station` | sí | |
| `lotCode` | sí | El código leído, de a lo más 100 caracteres y sin caracteres de control. Si el lector no pudo leer, el PLC manda `"No read"` (19 de diciembre; no hay relectura). STR lo toma como lectura fallida («Código vacío»), no como un lote, aunque exista uno con ese nombre. Vacío (`""`) también deja el bin en revisión. |
| `occurredAt` | sí | |
| `resent` | no | `true` si viene del CSV: el bin ya no está detenido y la respuesta solo informa. |

Respuesta `200`:

```json
{ "requestId": "R-000123", "decision": "valid", "lotCode": "L-2026-1201", "reason": null }
```

```json
{ "requestId": "R-000124", "decision": "review", "lotCode": "L-9999", "reason": "Lote no registrado" }
```

| `decision` | Qué hace el PLC |
|---|---|
| `valid` | Suelta el bin. |
| `review` | Deja el bin detenido. El operador lo revisa y decide con el botón del panel: el PLC lo suelta o lo rechaza, y le manda la decisión a STR (2). |
| `failed` | Solo en un reenvío de una lectura que STR ya no pudo procesar tras sus reintentos: no suelta el bin y lo trata como en la sección 2. |

Motivos de `review` hoy: «Código vacío», «Lote no registrado», «Lote ya cerrado».

El PLC confirmó `valid` para soltar el bin (19 de diciembre). Si STR no responde en 5 s, el bin se detiene y el operador
valida a mano si es el lote correcto (5).

**Por confirmar (M5):**
- Qué espera el PLC cuando el lote no es válido: `review` u otro valor.
- Al reenviar su CSV, ¿manda un request a la vez o varios al mismo tiempo? Hasta unas 400 lecturas simultáneas, STR
  contesta todas con su decisión; con más, a muchas les contesta `202`.

## 2. Decisión del operador sobre un bin en revisión

**Ya está en STR** ([ADR 0023](../decisiones/0023-liberacion-con-el-boton-del-plc.md)). El operador revisa el bin y
decide con el botón del panel de Rochin, con STR funcionando o caído: si presiona continuar, el PLC suelta el bin; si
no, lo rechaza. El PLC le manda a STR la decisión, y STR la registra en el bin de esa lectura. STR ya no decide: la
vista Operación muestra los bins en revisión, sin botones.

Construido como lo propusimos; el formato está **por confirmar (M14)**:

`POST /integrations/plc/v1/reception/decisions`

```json
{
  "requestId": "D-000124",
  "station": "recepcion-1",
  "readRequestId": "R-000124",
  "decision": "released",
  "occurredAt": "2026-12-11T08:17:02-07:00"
}
```

| Campo | Obligatorio | Notas |
|---|---|---|
| `station` | sí | La misma estación de la lectura, no la del panel: STR busca el bin por estación y `readRequestId`. Con otra estación, la decisión no encuentra su bin y queda esperando. |
| `readRequestId` | sí | El `requestId` de la lectura que quedó en revisión. |
| `decision` | sí | `released` (el operador presionó continuar) o `rejected` (no lo presionó). |
| `operator` | no | Quién decidió, si el panel lo sabe. Va a la bitácora; sin él queda «panel del PLC». |

Respuesta `200`: `{ "requestId": "D-000124", "accepted": true, "duplicate": false }`. Pasa por el inbox con su clave,
así que el reenvío desde el CSV no duplica nada. Si la decisión llega antes que su lectura (por el orden del CSV), STR
la aplica cuando llega la lectura.

STR guarda cada decisión que llega (`reception_decisions`), con lo que hizo con ella (decisiones del usuario del 22 de
diciembre de 2026, ADR 0023):
- liberar un bin en revisión lo liga a su lote si el lote está registrado; si estaba cerrado, lo reabre (E15);
- liberar un bin cuyo lote no está registrado, o sin código («No read»), lo deja **rechazado**, sin lote, y avisa en el
  dashboard: STR no crea el lote ni lo liga a otro. Ese bin no debe entrar a la línea: el operador no presiona
  continuar con un lote que no está registrado o sin código, y si ya lo presionó, el bin se saca a mano. El PLC no
  recibe ningún aviso de STR en ese caso; la consulta del estado dice `rejected`;
- rechazar un bin lo deja rechazado, también si STR lo había validado (la respuesta a la lectura se perdió y el
  operador no presionó continuar); ese caso se avisa en el dashboard;
- liberar un bin que STR había validado no cambia nada;
- una segunda decisión para el mismo bin no cambia nada y se avisa: la primera vale. También sobre un bin validado:
  después de una liberación, un rechazo no lo saca de su lote.

Una decisión que llega antes que su lectura espera, y se ve en la vista Técnico («Decisiones del panel sin lectura») y
en el diagnóstico hasta que la lectura llega. Las decisiones que STR no aplicó tal como llegaron, con su motivo, se ven
en la vista Técnico («Decisiones del panel con motivo») y en el diagnóstico, aunque el aviso del dashboard ya se haya
perdido.

Lo que llega del CSV es distinto (decisión del usuario del 22 de diciembre). Con STR caído, el operador valida el bin a
mano y lo deja pasar, y su fruta se empaca; el CSV solo guarda esos bins. Cuando STR vuelve, una lectura con
`"resent": true` que STR no había recibido se registra tal como la manda el PLC: el bin queda **liberado** con el lote
de su código, aunque no estuviera registrado (STR lo crea) o ya hubiera cerrado (no se reabre), y sin lote si fue
«No read». STR no activa el lote, tampoco uno registrado que esperaba su primer bin: cambiaría el lote que corre en el
Sizer por un bin que ya pasó. Si STR no lo habría validado, avisa en el dashboard y contesta `review` con el motivo; si
sí, contesta `valid`. La liberación del panel de ese bin, si llega, no cambia nada. Para el
PLC, la consulta del estado dice `released`; dentro de STR el bin tiene un estado propio, «Liberado a mano (CSV)»
(`ReleasedFromCsv`), para saber cuántas lecturas entran así (decisión del usuario del 22 de diciembre).

Lo mismo vale si STR sí había guardado la lectura pero el PLC no recibió la respuesta (`503` breve o la red) y la
mandó al CSV: el reenvío con `"resent": true` es un duplicado y contesta lo mismo que la primera vez, pero STR lo
registra aparte, una sola vez, en el inbox (clave `v1:estación:requestId:csv`). Si el bin estaba en revisión, o STR lo
había rechazado porque el panel lo liberó sin lote registrado, queda «Liberado a mano (CSV)» con el lote de su código,
sin activarlo. Uno validado, o rechazado porque el operador no presionó continuar, no cambia. Si STR no tiene el bin
porque su lectura no se pudo procesar, el registro del CSV falla y, tras sus reintentos, queda en los eventos sin
procesar de la vista Técnico: hay que registrar ese bin a mano. Depende de que el reenvío traiga
`"resent": true` (sección 1): sin esa marca, STR lo trata como una lectura en vivo.

**Por confirmar (M14):** que el PLC mande la decisión siempre que ya haya mandado la lectura, también un rechazo, y
que la guarde en el CSV si STR no responde. Si la respuesta de STR a la lectura se pierde en la red, el bin se detiene;
si el operador no presiona continuar, se rechaza y hoy no va al CSV. Si el PLC no manda ese rechazo, STR se queda con
el bin validado y ligado a su lote, o en revisión para siempre, con fruta que nunca entró a la línea.

**Por confirmar (M13):** la marca de «validado a mano» es `"resent": true`: como el CSV solo guarda bins aceptados,
STR registra como liberado lo que llega con ella (párrafo anterior). Falta confirmar que el reenvío la trae siempre.
Sin ella, STR toma la lectura como en vivo y la vuelve a validar contra el lote: si el lote no está registrado o ya
cambió, el bin queda en revisión aunque la fruta ya pasó.

### Estado de una lectura

**Ya está en STR.** Solo hace falta cuando STR contestó `202`: el PLC pregunta si ya decidió. Es una consulta: no
cambia nada en STR.

`GET /integrations/plc/v1/reception/reads/{station}/{requestId}`

Respuesta `200`:

```json
{ "requestId": "R-000124", "status": "review", "decidedAt": null }
```

`decidedAt` solo trae valor con `released` o `rejected`: es cuando se registró la decisión del operador.

| `status` | Qué hace el PLC |
|---|---|
| `valid` | Suelta el bin. |
| `review` | Deja el bin detenido y el operador decide con el botón (2). |
| `released` / `rejected` | Ya hay una decisión del operador registrada. |
| `pending` | STR lo guardó pero todavía no decide: la lectura espera en la cola o se está reintentando. Sigue esperando. |
| `failed` | STR no pudo procesar la lectura tras sus reintentos y no la va a procesar. No suelta el bin (abajo). |

`404` si STR no tiene esa lectura, por ejemplo porque recibió `400`. El PLC la trata como `failed`.

Con `failed` la lectura no llegó a STR y su bin no existe ahí. No es como con STR caído: STR ya contestó, así que la
lectura no queda en el CSV. Por eso el operador **no** la libera con el botón: una decisión sobre esa lectura no
encontraría bin y la fruta entraría sin bin de entrada en STR. El bin se saca a mano: la línea no tiene relectura (19
de diciembre). Reenviar el mismo `requestId` solo repite `failed`. **Por confirmar (M16):** cómo vuelve a entrar ese
bin a la línea; si vuelve a pasar por el lector, esa lectura lleva otro `requestId` y STR la procesa como nueva.

## 3. Peso de un bin de entrada

**Ya está en STR.**

`POST /integrations/plc/v1/reception/weights`

```json
{
  "requestId": "W-000123",
  "station": "recepcion-1",
  "readRequestId": "R-000123",
  "netWeightKg": 381.2,
  "occurredAt": "2026-12-11T08:15:41-07:00"
}
```

| Campo | Obligatorio | Notas |
|---|---|---|
| `readRequestId` | sí | El `requestId` de la lectura de ese mismo bin. Así el peso queda en su bin y no en otro. |
| `netWeightKg` | sí | Neto: la tara la hace automatización. Mayor que 0. |

Respuesta `200`: `{ "requestId": "W-000123", "accepted": true, "duplicate": false }`. No hay que esperar nada más.

Si STR todavía no tiene la lectura (porque llegó después, o se quedó en el CSV y el peso no), acepta el peso igual y lo
deja pendiente de ligar. Cuando llega la lectura, el peso queda en su bin. Si la lectura nunca llega o termina en
`failed`, el peso no se pierde: aparece en la vista Técnico, en «Pesos sin lectura».

El peso queda en su bin aunque el bin esté en revisión: al liberarse lo conserva, y uno rechazado lo guarda sin lote.
Si no pudo pesar, hoy el PLC manda un número aleatorio (19 de diciembre; nunca ha pasado, y no hay repesaje ni peso a
mano). **Por confirmar (M17):** que mande el peso vacío o una marca de error, nunca un número inventado: STR lo
registraría como el peso real del bin y llegaría al ERP.
Un segundo peso para la misma lectura no reemplaza al primero, porque sería un repesaje (E5): queda en «Pesos sin
lectura».

El PLC hoy no manda el `readRequestId`, pero se acordó que lo puede agregar (19 de diciembre). **Por confirmar (M5):**
si el peso llega siempre después de la validación; depende de la posición de la cámara.

## 4. Bin de salida

**Ya está en STR.** El PLC manda el código del bin y la salida en el JSON (M6, 19 de diciembre). El `PackComplete` de
cada salida lo recibe STR del Sizer (M7).

`POST /integrations/plc/v1/outbound-bins`

```json
{
  "requestId": "O-000045",
  "station": "binfiller-3",
  "outletId": 3,
  "binCode": "BIN-0001",
  "netWeightKg": 402.7,
  "occurredAt": "2026-12-11T09:02:10-07:00"
}
```

| Campo | Obligatorio | Notas |
|---|---|---|
| `station` | sí | Como en las demás secciones, pero de a lo más 50 caracteres. |
| `outletId` | sí | La salida donde se llenó el bin, mayor que 0. STR liga el bin con el pack más antiguo sin bin de esa salida. |
| `binCode` | sí | Código único del bin (los bins de salida lo traen desde vacíos). |
| `netWeightKg` | no | Si viene, el bin se manda al ERP. |

Respuesta `200`: `{ "requestId": "O-000045", "accepted": true, "duplicate": false }`.

**Por confirmar (M6):** si la salida que manda el PLC usa la misma numeración que las salidas del Sizer. Si no, STR
necesita una tabla de equivalencias en la configuración. El mecatrónico también va a revisar si el PLC puede recibir
el `PackComplete` (no validado).

## 5. Modo sin STR

En una emergencia la línea puede seguir sin STR, y lo decide el supervisor (M11, 19 de diciembre). El PLC no manda un
aviso al entrar ni al salir: por el latido (6) sabe si STR responde, y mientras no responde guarda en el CSV lo que
pasa y lo reenvía cuando STR vuelve (M4). El bin que llega en ese tiempo se detiene, el operador valida a mano si es el
lote correcto y decide con el botón (2).

Así STR no tiene un endpoint para el modo sin STR. **Hoy el periodo solo queda registrado si STR estuvo caído**
(`service_runs`, ADR 0016). Si lo que falla es la red entre el PLC y STR, con STR corriendo, no queda ningún registro:
STR guarda en memoria solo el último latido de cada estación, y al volver el latido el hueco desaparece. Las lecturas
de ese periodo llegan después con el reenvío del CSV y, con `"resent": true`, STR las registra como liberadas, porque
la línea las aceptó a mano (sección 2, M13). El usuario decidió que no hace falta registrar ese periodo (22 de diciembre de 2026).

## 6. Latido

**Ya está en STR.** Para distinguir una línea parada de un PLC sin comunicación (M10).

`POST /integrations/plc/v1/heartbeat`

```json
{ "station": "plc", "sentAt": "2026-12-11T10:00:10-07:00" }
```

Respuesta `200`: `{ "serverTime": "2026-12-11T17:00:10Z" }`. No lleva `requestId` y no se reenvía desde el CSV: solo
dice que la comunicación está viva.

| Campo | Obligatorio | Notas |
|---|---|---|
| `station` | sí | De 1 a 64 caracteres: letras sin acentos, números, punto, guion o guion bajo (`plc`, `recepcion-1`). Cada estación que mande latido se vigila por separado. Es el único dato que mandará el PLC (19 de diciembre). |
| `sentAt` | no | La hora del PLC. STR valida el formato, pero cuenta el latido desde que le llega. |

Responde `400` con `{ "error": "…" }` si falta `station` o no cumple el formato, si el JSON no es válido, o si la
estación no está en `Plc:Stations`. En planta van ahí las estaciones que acuerde el mecatrónico: el latido no pide
clave, y sin la lista cualquiera en la red podría llenar el tope con nombres inventados. Sin la lista (desarrollo), el
tope es de 32 estaciones con latido; se libera un lugar al quitar una estación en la vista Técnico o al reiniciar STR.

Si una estación que ya mandó latido deja de mandarlo por más de `Plc:HeartbeatTimeoutSeconds` (30 s por omisión), la
vista Técnico pone al PLC en rojo y dice cuál. Mientras no llegue el primer latido, STR se comporta como antes: solo
sabe cuándo llegó el último evento. El último latido de cada estación vive en memoria: al reiniciar STR se vacía, y
cada estación vuelve a aparecer con su siguiente latido. Una estación que deja de mandarlo sigue en rojo hasta que
vuelve, hasta reiniciar STR o hasta quitarla con «Quitar» en la vista Técnico (`DELETE /api/plc/heartbeats?station=…`).
Quitarla no cambia la trazabilidad: si vuelve a mandar latido, aparece otra vez.

Confirmado el 19 de diciembre: uno por estación, cada 10 segundos. Con el límite de 30 s, STR marca una estación en
rojo después de tres latidos perdidos.

## Fuera de esta versión

- **Modbus TCP**, la segunda opción (M1). Si se usa, un traductor convierte los registros a estos mismos mensajes: el
  significado no cambia.
- **Autenticación.** El PLC usará HTTPS (19 de diciembre); la clave en un encabezado llega con la fase de claves de
  equipos del diseño de seguridad (M15).
- El contrato provisional de [plc.md](plc.md) (`POST /integrations/plc/events`) sigue en STR, pero el simulador ya no lo
  usa: todo va por este contrato.
