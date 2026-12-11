# 0019. Contrato STR–PLC, versión 1

**Estado:** propuesta (11 de diciembre de 2026). Falta que el mecatrónico la valide; no está implementada.

## Contexto
El 11 de diciembre el mecatrónico respondió casi todas las preguntas del PLC ([preguntas-abiertas.md](../preguntas-abiertas.md)):
el PLC le manda requests a una API REST de STR, con un id único en cada uno (M1, M2, M3); si STR no responde, los
guarda en un CSV (M4); detiene el bin de recepción hasta que STR valida y le da 5 segundos (M5); en la salida solo manda
el código del bin, y el `PackComplete` lo toma STR del Sizer (M6, M7); puede mandar un latido (M10); y en una
emergencia la línea podría seguir sin STR (M11).

El contrato provisional de [plc.md](../integraciones/plc.md) no alcanza:

- `POST /integrations/plc/events` solo guarda el evento en el inbox y responde. No le dice al PLC si el lote es
  válido, y el PLC está esperando esa respuesta con el bin detenido.
- El peso va a la lectura más antigua sin peso de la estación, y no a la suya: es el defecto conocido del peso (README,
  «Pendientes»).
- Pide la salida del Sizer en el bin de salida, y el PLC no la va a mandar.
- No hay latido ni forma de registrar cuándo la línea trabajó sin STR.

## Decisión
Proponer al mecatrónico el contrato de [plc-contrato-v1.md](../integraciones/plc-contrato-v1.md), bajo
`/integrations/plc/v1`, y construirlo cuando lo valide. Lo principal:

- **La lectura de recepción se contesta con una decisión.** `POST /reception/reads` responde `valid` (suelta el bin) o
  `review` (lo deja detenido). Un bin en revisión se consulta con `GET /reception/reads/{station}/{requestId}` hasta que
  el operador lo libera o lo rechaza.
- **El peso trae el `requestId` de su lectura** (`readRequestId`). Así cae en su bin aunque ese bin esté en revisión o
  haya otro esperando, y desaparece el defecto del peso.
- **El bin de salida se liga por estación.** El PLC manda la estación (el lector del bin filler) y el código del bin; la
  salida del Sizer sale de la configuración, porque nada de la planta va fijo en el código.
- **Un `requestId` repetido devuelve la misma respuesta.** La clave del inbox es `station:requestId`, como hoy
  `station:eventId`. Lo que el PLC reenvía desde su CSV no crea nada nuevo.
- **Un `requestId` repetido con otro contenido se rechaza.** Falta saber si el id del PLC se reinicia (M3). Si se
  reiniciara, un bin nuevo llegaría con un id ya usado: el inbox lo tomaría por duplicado, se perdería la lectura y
  STR contestaría la decisión del bin anterior, que pudo ser `valid`. Para que eso no pase, ante un duplicado STR
  compara los campos del request con los del mensaje que ya guardó en el inbox, sin `resent`; los campos y no el
  texto, que puede cambiar de orden o de espacios. Si coinciden, es un reenvío y responde lo mismo. Si no, responde
  `409`, no procesa nada y lo deja visible en la vista Técnico. Por eso `occurredAt` pasa a ser obligatoria: es lo que
  distingue un reenvío de un bin nuevo del mismo lote. El índice `UNIQUE (station, request_id)` se queda: si el id se
  reinicia, la solución es que el PLC lo haga irrepetible (con la fecha o un número de arranque), no debilitar la clave.
- **El modo sin STR es un evento.** El PLC avisa cuándo entra y cuándo sale (`POST /line-mode`), y el aviso pasa por el
  inbox como cualquier otro. Junto con `service_runs` (ADR 0016) queda el periodo sin trazabilidad.
- **El latido no es un evento.** `POST /heartbeat` solo actualiza en memoria la hora del último latido por estación,
  como el callback del Sizer actualiza `SizerConnectionStatus`. No cambia la trazabilidad y repetirlo no duplica nada,
  así que no pasa por el inbox ni se guarda en la base.

### Cómo responde STR en menos de 5 segundos
El endpoint de la lectura guarda el mensaje en el inbox, como hoy, y despierta al `InboxProcessor` en vez de esperar su
siguiente vuelta (hoy duerme 1 s cuando no hay nada). Luego espera a que ese mensaje quede procesado, con un límite de
3 s (configurable), y lee la decisión del bin de entrada. Para encontrarlo, el bin guarda el `requestId` de su lectura,
con un índice `UNIQUE (station, request_id)`: un bin por lectura, y la segunda lectura con el mismo id choca en la base.

- Si el mensaje se procesó a tiempo, responde `200` con la decisión.
- Si no, responde `202`: el mensaje ya está guardado y se va a procesar. El PLC deja el bin detenido y consulta el estado.
- Si el request repite un `requestId`, el inbox lo reconoce como duplicado y el endpoint responde la decisión ya
  guardada, o espera igual si todavía no se procesa.

Así se conservan las reglas de siempre: toda entrada pasa por el inbox con clave única, cada evento se procesa en una
sola transacción, el orden del inbox se respeta y los avisos a SignalR salen después del commit. Solo cambia que el
endpoint espera el resultado.

## Alternativas consideradas
- **Procesar la lectura dentro del request, sin pasar por el `InboxProcessor`.** Respondería más rápido, pero habría dos
  caminos de proceso, y la lectura podría adelantarse a un mensaje anterior todavía pendiente: un `BatchChange` del
  Sizer que cierra un lote cambia la decisión. Se descarta.
- **Que el PLC consulte siempre el estado, sin esperar en el request.** Más simple en STR, pero el PLC tendría que
  consultar en cada bin, aunque casi todos sean válidos. Queda solo para el `202` y los bins en revisión.
- **Ligar el peso como hoy, a la lectura más antigua sin peso.** No necesita nada del PLC, pero deja el defecto del peso.
  Queda como respaldo si el PLC no puede mandar `readRequestId`. Si los bins de entrada traen código propio (E4),
  ese código serviría igual que `readRequestId`.
- **Modbus TCP** (segunda opción del mecatrónico). Se deja fuera de esta versión. Si se usa, un traductor convierte
  los registros a los mismos mensajes; el contrato no cambia de significado.

## Consecuencias
- STR queda en el ciclo de control de la recepción. Si STR está lento o caído, los bins se detienen hasta que el PLC
  pase a su modo sin STR. La vista Técnico tiene que mostrarlo rápido: para eso sirve el latido.
- Un mensaje que falla en la cabeza del inbox detiene la cola: se reintenta cada 2 s hasta 10 veces. Mientras tanto, las
  lecturas responden `202` y los bins esperan. Hoy pasa sobre todo con `Traceability:ActivateBatchesInSizer` encendida,
  que llama al Sizer durante el proceso y por `SizerCallGate` puede tardar más de 5 s. Es el pendiente de diseño de
  esa bandera (README); este contrato lo vuelve más urgente, pero no lo resuelve.
- Lo que el PLC reenvía desde el CSV llega tarde. Una lectura reenviada describe un bin que ya pasó, y su decisión no
  detiene nada. Qué hacer con un bin que entró sin validar es pregunta del encargado (E12).
- El bin de entrada lleva una columna nueva (`request_id`) con su índice único, y hace falta una migración. Los bins
  que ya existen se quedan sin ella.
- El contrato provisional se queda mientras lo use el simulador. Cuando el nuevo esté listo, el simulador pasa a `v1`
  y el provisional se quita.
- **Por confirmar con el mecatrónico** (detalle en el contrato): si el `requestId` se reinicia y cuándo (M3); si
  `valid` y `review` le bastan; qué hace si STR no responde en 5 s; cada cuánto consulta un bin en revisión; si puede
  mandar `readRequestId` con el peso; cómo se sabe de qué bin filler viene un bin de salida (M6); cada cuánto manda el
  latido; si reenvía el CSV solo y en orden, y si marca lo reenviado; quién decide entrar al modo sin STR; y si su red
  está aislada o hace falta una clave.
