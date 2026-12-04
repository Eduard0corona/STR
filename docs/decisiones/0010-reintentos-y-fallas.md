# 0010. Reintentos y fallas en el inbox y el outbox

**Estado:** aceptada (30 de noviembre de 2026)

## Contexto
Un mensaje puede fallar porque el handler lanza un error, porque la base, el Sizer o el ERP no responden, o porque
una llamada vence por timeout. Los workers no distinguían un timeout de `HttpClient`, que llega como
`TaskCanceledException`, de un apagado de STR: el timeout escapaba sin contar el intento ni guardar el error, y el
mismo mensaje se reintentaba para siempre delante de todos los demás.

## Decisión
- **Inbox:** cada falla deshace la transacción del mensaje y cuenta un intento. Se reintenta a los 2 s, en orden de
  llegada. Tras 10 intentos (`InboxProcessor.MaxAttempts`) el mensaje queda fuera de la cola y se muestra en el
  dashboard. Esta espera no sirve para los eventos que llaman al Sizer (ver «Consecuencias»).
- **Outbox:** cada falla cuenta un intento y espera 5 s, 10 s, 20 s… hasta 10 min. Nunca se abandona: la entrega es
  «al menos una vez», así que el destino debe reconocer la clave de idempotencia o el adaptador consultar antes de
  enviar ([ADR 0004](0004-outbox-con-reintentos.md)). Si SAP acepta esa clave sigue abierto (E11).
- Un timeout cuenta como falla, igual que cualquier otro error. Solo el apagado del worker, con su token cancelado,
  deja el mensaje pendiente sin contar el intento.
- Si falla el aviso a SignalR, se registra y no se deshace nada: el mensaje ya quedó confirmado.

## Consecuencias
- Un mensaje roto detiene la cola del inbox solo unos 20 s, más lo que tarde cada intento.
- Un evento del inbox puede quedar fuera tras 10 intentos, y los siguientes se procesan sin él. Con el Sizer sin
  responder al activar un lote, eso puede dejar un peso en el bin equivocado. Queda como pendiente de diseño
  (README, «Pendientes»), ligado a las preguntas E8 y E12.
- **Choca con la restricción del Sizer.** Con `Traceability:ActivateBatchesInSizer` encendida, el handler llama a
  `GetCurrentBatches` y `ChangeBatch`. Si el Sizer falla rápido (responde -1, un error HTTP o algo inesperado), cada
  reintento lo vuelve a llamar a los 2 s: hasta 10 escrituras y 10 lecturas en unos 20 s, y cada una bloquea la
  pantalla del operador. Eso rompe la regla de su API, nada en ciclo ni por debajo de 5 s. Mientras la bandera siga
  apagada no ocurre; antes de encenderla hay que resolver el pendiente de diseño, con una espera mínima o creciente
  para los eventos que llaman al Sizer, o sacando `ChangeBatch` de la transacción del evento. Actualización: desde el
  [ADR 0014](0014-llamadas-y-claves-del-sizer.md) toda llamada al Sizer espera al menos 5 s desde la anterior. Eso
  resuelve la mitad de la regla: los reintentos siguen siendo llamadas en ciclo, hasta 10 intentos con
  `GetCurrentBatches` y quizá `ChangeBatch` cada uno, y luego el abandono. Esa parte sigue pendiente.
- Mientras ningún destino deduplique, un envío que el ERP aplicó pero cuya respuesta venció por timeout se reenvía y
  puede quedar dos veces en el ERP. Hoy el único adaptador escribe al log; los de SAP y Oracle tendrán que cumplir el
  requisito de arriba.
- El dashboard muestra los mensajes abandonados, pero todavía no permite reprocesarlos.
- Las pruebas de `InboxProcessor` y `OutboxDispatcher` cubren estos casos, incluido el timeout frente al apagado.
