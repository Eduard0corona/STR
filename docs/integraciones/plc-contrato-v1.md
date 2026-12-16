# Contrato STR–PLC, versión 1 (propuesta)

**Estado: propuesta para validar con el mecatrónico.** Sale de sus respuestas del 11 de diciembre de 2026
([preguntas-abiertas.md](../preguntas-abiertas.md)) y del [ADR 0019](../decisiones/0019-contrato-plc-v1.md). De esta
versión, STR ya recibe la lectura (1), su estado (2), el peso (3) y el latido (6), y deja a la vista cada request
rechazado. Falta el bin de salida (4) y el modo sin STR (5). El simulador del dashboard manda la lectura y el peso por
este contrato, con la estación `simulador`, y el bin de salida por el provisional de [plc.md](plc.md). No manda latido:
una estación de prueba que lo deja de mandar pone al PLC en rojo hasta quitarla en la vista Técnico (6). Lo marcado **Por
confirmar** es lo que falta acordar: si el mecatrónico cambia algo, solo cambia el proyecto `Str.Integrations.Plc`.

Para probarlo contra STR antes de programar el PLC, con los requests listos para copiar:
[guion de prueba](../pruebas/guion-plc-v1.md).

## Cómo se habla

- **El PLC llama a STR.** STR expone una API REST con JSON, y el PLC manda un request por cada cosa que pasa en la
  línea. STR nunca llama al PLC (respuesta a M2).
- **Dirección:** `http://<IP de STR en la red del PLC>:5080/integrations/plc/v1/...`. El servidor de STR puede tener
  una conexión a la red de trazabilidad y otra a la del PLC (M9); escucha en las dos.
- **`requestId` y `station`** llevan de 1 a 64 caracteres: letras sin acentos, números, punto, guion o guion bajo
  (`R-000123`, `recepcion-1`). Sin `:`, porque STR guarda cada request con la clave `v1:estación:requestId`.
- **Cada request lleva un `requestId` único** (M3). Si el PLC manda dos veces el mismo `requestId` desde la misma
  estación, STR no lo procesa otra vez y responde lo mismo que la primera vez. Por eso un reenvío nunca duplica nada.
- **Un `requestId` repetido tiene que traer el mismo contenido.** STR compara el request repetido con el que guardó,
  sin contar `resent`. Si es igual, es un reenvío. Si cambia algo, por ejemplo `occurredAt` o el código, no es un
  reenvío sino un id usado dos veces: STR responde `409`, no procesa nada y lo marca en la vista Técnico. Así un id
  repetido nunca suelta un bin con la decisión de otro.
  **Por confirmar (M3):** si el `requestId` se reinicia (por ejemplo tras un corte de energía) y cuándo. Si se
  reinicia, cada bin nuevo con un id ya usado caería en el `409` y quedaría detenido. Para evitarlo, el id tendría
  que llevar algo que no se repita, como la fecha o un número de arranque del PLC (`20261211-000123`).
- **`station`** dice qué lector o equipo manda el request (por ejemplo `recepcion-1` o `binfiller-3`). La lista de
  estaciones se acuerda con el mecatrónico y se configura en STR.
- **`occurredAt`** es la hora del evento en el PLC, en ISO 8601 con zona (`2026-12-11T08:15:30-07:00`). Es obligatoria
  en todo request con `requestId`: con ella se distingue un reenvío de un id usado dos veces. Sin zona, STR responde
  `400`: la tomaría como hora del servidor y la lectura quedaría corrida.
- **Pesos** en kilogramos netos, como número (`381.2`).
- Si STR no responde, el PLC guarda el request en su CSV y lo reenvía después con el mismo `requestId` (M4).
  **Por confirmar:** que el reenvío sea automático, en el mismo orden, y que lleve `"resent": true`.

### Respuestas y errores

| Código | Quiere decir | Qué hace el PLC |
|---|---|---|
| `200` | STR lo guardó y, si aplica, ya decidió. | Sigue. |
| `202` | STR lo guardó, pero no alcanzó a decidir a tiempo. | Deja el bin detenido y consulta el estado ([2](#2-estado-de-una-lectura-en-revisión)). |
| `400` | El request está mal formado: falta un campo o un valor no sirve. El cuerpo dice cuál. STR no guardó nada. | No lo reenvía igual: es un error de programación. Si era una lectura, no suelta el bin y lo trata como `failed` (sección 2). |
| `409` | El `requestId` ya se usó con otro contenido. STR no procesó nada. | Igual que con `400`, y no consulta el estado: ese `requestId` es de otra lectura, y la consulta daría el estado de aquella. |
| `503`, error de red o sin respuesta | STR no pudo guardarlo. | Lo guarda en el CSV y lo reenvía con el mismo `requestId`. |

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
| `lotCode` | sí | El código leído, de a lo más 100 caracteres y sin caracteres de control. Si el lector no pudo leer, va vacío (`""`) y el bin queda en revisión. |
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
| `review` | Deja el bin detenido: el operador lo libera con validación visual o lo rechaza y lo saca a mano. El PLC consulta el estado (2) hasta que cambie. |
| `failed` | Solo en un reenvío de una lectura que STR ya no pudo procesar tras sus reintentos: no suelta el bin y lo trata como en la sección 2. |

Motivos de `review` hoy: «Código vacío», «Lote no registrado», «Lote ya cerrado».

**Por confirmar (M5):**
- ¿Basta con `valid` y `review`, o el PLC necesita otro valor?
- Si STR no responde en 5 s, ¿qué hace el PLC con el bin? Proponemos que lo mantenga detenido y reintente con el
  mismo `requestId`. Si STR no vuelve, entra al modo sin STR (5).
- Al reenviar su CSV, ¿manda un request a la vez o varios al mismo tiempo? Hasta unas 400 lecturas simultáneas, STR
  contesta todas con su decisión; con más, a muchas les contesta `202`.

## 2. Estado de una lectura en revisión

**Ya está en STR.** Mientras un bin está en revisión, el PLC pregunta si el operador ya decidió. Es una consulta: no
cambia nada en STR.

`GET /integrations/plc/v1/reception/reads/{station}/{requestId}`

Respuesta `200`:

```json
{ "requestId": "R-000124", "status": "released", "decidedAt": "2026-12-11T08:17:02-07:00" }
```

| `status` | Qué hace el PLC |
|---|---|
| `review` | Sigue esperando. |
| `released` | El operador lo liberó: suelta el bin. |
| `rejected` | El operador lo rechazó: el bin se saca a mano. |
| `valid` | Era válido desde el principio. |
| `pending` | STR lo guardó pero todavía no decide: la lectura espera en la cola o se está reintentando. Pasa solo si respondió `202`. Sigue esperando. |
| `failed` | STR no pudo procesar la lectura tras sus reintentos y no la va a procesar. No suelta el bin. |

`404` si STR no tiene esa lectura, por ejemplo porque recibió `400`. El PLC la trata como `failed`.

Con `failed` la lectura no llegó a STR: el bin no aparece en la pantalla de Operación para liberarlo o rechazarlo.
El operador lo saca a mano o, cuando STR vuelva a funcionar, lo hace leer otra vez. Esa segunda lectura lleva otro
`requestId` y se procesa como nueva; reenviar el mismo `requestId` solo repite `failed`.

**Por confirmar:** proponemos consultar cada 2 segundos mientras el bin está en revisión o en `pending`, y qué hace la
línea con un bin en `failed`.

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
Un segundo peso para la misma lectura no reemplaza al primero, porque sería un repesaje (E5): queda en «Pesos sin
lectura».

**Por confirmar:** que el PLC pueda mandar el `requestId` de la lectura junto con el peso. Si no puede, STR usaría la
regla de hoy (la lectura más antigua sin peso de la estación), que es la que da el defecto conocido del peso.

## 4. Bin de salida

En la salida el PLC solo manda el código del bin (M6). El `PackComplete` de cada salida lo recibe STR del Sizer (M7).

`POST /integrations/plc/v1/outbound-bins`

```json
{
  "requestId": "O-000045",
  "station": "binfiller-3",
  "binCode": "BIN-0001",
  "netWeightKg": 402.7,
  "occurredAt": "2026-12-11T09:02:10-07:00"
}
```

| Campo | Obligatorio | Notas |
|---|---|---|
| `station` | sí | El lector del bin filler. STR sabe por configuración a qué salida del Sizer corresponde, y liga el bin con el pack más antiguo sin bin de esa salida. |
| `binCode` | sí | Código único del bin (los bins de salida lo traen desde vacíos). |
| `netWeightKg` | no | Si viene, el bin se manda al ERP. |

Respuesta `200`: `{ "requestId": "O-000045", "accepted": true, "duplicate": false }`.

**Por confirmar (M6, la más importante):** que cada bin filler tenga su lector, o que el PLC diga de qué bin filler
viene el código. Sin eso STR no sabe con qué pack ligar el bin.

## 5. Modo sin STR

En una emergencia la línea puede seguir sin STR (M11). Para que ese periodo quede registrado, el PLC avisa cuándo entra
y cuándo sale. Si STR está caído, el aviso va al CSV y llega con el reenvío.

`POST /integrations/plc/v1/line-mode`

```json
{ "requestId": "M-000003", "station": "plc", "mode": "without-str", "occurredAt": "2026-12-11T10:00:00-07:00" }
```

`mode`: `without-str` al entrar y `normal` al salir. Respuesta `200` como en 3.

**Por confirmar:** quién decide entrar al modo sin STR, y que el PLC pueda mandar este aviso.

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
| `station` | sí | De 1 a 64 caracteres: letras sin acentos, números, punto, guion o guion bajo (`plc`, `recepcion-1`). Cada estación que mande latido se vigila por separado. |
| `sentAt` | no | La hora del PLC. STR valida el formato, pero cuenta el latido desde que le llega. |

Responde `400` con `{ "error": "…" }` si falta `station` o no cumple el formato, si el JSON no es válido, o si ya
hay 32 estaciones con latido y llega otra: el tope evita que la red llene la memoria de STR. Se libera un lugar al quitar
una estación en la vista Técnico o al reiniciar STR.

Si una estación que ya mandó latido deja de mandarlo por más de `Plc:HeartbeatTimeoutSeconds` (30 s por omisión), la
vista Técnico pone al PLC en rojo y dice cuál. Mientras no llegue el primer latido, STR se comporta como antes: solo
sabe cuándo llegó el último evento. El último latido de cada estación vive en memoria: al reiniciar STR se vacía, y
cada estación vuelve a aparecer con su siguiente latido. Una estación que deja de mandarlo sigue en rojo hasta que
vuelve, hasta reiniciar STR o hasta quitarla con «Quitar» en la vista Técnico (`DELETE /api/plc/heartbeats?station=…`).
Quitarla no cambia la trazabilidad: si vuelve a mandar latido, aparece otra vez.

**Por confirmar:** proponemos un latido cada 10 segundos, y que lo mande cada estación que hable con STR o solo una
(`plc`).

## Fuera de esta versión

- **Modbus TCP**, la segunda opción (M1). Si se usa, un traductor convierte los registros a estos mismos mensajes: el
  significado no cambia.
- **Autenticación.** Hoy se asume una red del PLC aislada. Si no lo es, se agrega una clave compartida en un header.
- El contrato provisional de [plc.md](plc.md) (`POST /integrations/plc/events`) sigue mientras el simulador lo use para
  el bin de salida. La recepción del simulador ya va por este contrato.
