# 0014. Llamadas espaciadas al Sizer y clave de los eventos de lote

**Estado:** aceptada (3 de diciembre de 2026)

## Contexto
La prueba con el simulador del Sizer ([pruebas/2026-12-03-simulador-sizer](../pruebas/2026-12-03-simulador-sizer/README.md))
encontró dos defectos:

1. **Clave de los eventos de lote.** La clave `{EventName}:{Id}:{EventTime}` usaba el texto de `EventTime` tal como
   llega. `GetEvents` lo devuelve sin fracción de segundo y el callback con 7 decimales, así que el mismo evento tenía
   dos claves. Al volver de una caída, el Sizer reenvía los callbacks pendientes (se vio con `PackComplete`) y la
   recuperación pide los mismos eventos: un `BatchChange` podía entrar dos veces al inbox. Con
   `ActivateBatchesInSizer` encendida, el repetido vuelve a cerrar los demás lotes activos.
2. **Llamadas seguidas.** `SizerSubscriptionWorker` mandaba `Subscribe`, `GetLastEventId` y `GetEvents` de los 4
   eventos en menos de un segundo, y los 4 `UnSubscribe` igual de seguidos. La API del Sizer atiende una petición a
   la vez, bloquea la pantalla del operador y pide no bajar de 5 segundos entre llamadas.

No se sabe si `GetEvents` trunca o redondea la fracción de segundo.

## Decisión
- **Clave.** Los eventos que traen `BatchGuid` usan `{EventName}:{Id}:{BatchGuid}`, así que la clave no depende de
  cómo `GetEvents` trate la hora. El `BatchGuid` separa un id repetido tras reiniciar la numeración, porque
  `BatchChange` y `BatchChangeStarted` salen una vez por lote (así se vio en la prueba). `BatchStageChanged` sale una
  vez por etapa, así que su clave lleva también `Stage`: `{EventName}:{Id}:{BatchGuid}:{Stage}`; sin ella, dos etapas
  del mismo lote con el mismo id tras un reinicio darían la misma clave. Un `BatchGuid` en ceros significa «nada» y
  no cuenta. Los eventos sin `BatchGuid` usan la hora al segundo, en UTC; ninguno de los 4 de `Sizer:Events` cae ahí.
  `PackComplete` sigue con `PackComplete:{BatchGuid}:{PackId}`.
- **Supuesto por confirmar.** Que `BatchGuid` llega igual por las dos vías se vio de forma indirecta con
  `PackComplete`: el inbox descartó los repetidos, que usan esa clave. Ningún evento de lote ha llegado todavía por
  `GetEvents`, así que no se ha visto cómo llega `Stage` por esa vía. Por eso `Stage` solo entra en la clave de
  `BatchStageChanged`, sobre el que STR no actúa: si llegara distinto, ese evento entraría dos veces sin efecto. La
  clave de `BatchChange`, el único que STR usa, no depende de él.
- **Una compuerta para todas las llamadas.** `SizerCallGate` es un singleton por el que pasan los dos clientes
  (SizerService y SizerEventService). Los registra `AddSizerClients`, que usa `Program.cs`, para que reciban la misma
  instancia. Sale una llamada a la vez, y la siguiente espera
  `Sizer:MinSecondsBetweenCalls` desde que terminó la anterior, aunque haya fallado. El valor por defecto es 5 s;
  la configuración puede alargarlo, y con menos STR no arranca.
- La espera ocurre antes de la petición, así que el timeout del cliente HTTP (15 s) solo cuenta la llamada.
- Al apagar, el worker reserva tiempo para los `UnSubscribe` espaciados (la pausa por cada evento, más 15 s) y el
  host espera ese tiempo.

## Consecuencias
- Una sincronización (al arrancar y cada 10 min) tarda de 40 a 60 s con 4 eventos. Los callbacks siguen llegando
  mientras tanto, porque no llaman al Sizer.
- Con `ActivateBatchesInSizer` encendida, la activación de un lote puede esperar su turno detrás de la
  sincronización, con la transacción del evento abierta y la cola del inbox detenida. Los reintentos del inbox ya no
  bajan de 5 s, pero siguen siendo llamadas en ciclo: hasta 10 intentos, cada uno con `GetCurrentBatches` y quizá
  `ChangeBatch`, y luego el abandono. Eso sigue pendiente ([ADR 0010](0010-reintentos-y-fallas.md)).
- Apagar STR tarda unos 20 s más. Si el proceso se mata antes, la suscripción queda en el Sizer; en la prueba eso no
  duplicó nada, porque el inbox descarta los callbacks que el Sizer reenvía.
- Cambia la clave de los eventos de lote. Si una base ya tiene eventos de lote con la clave vieja, el primero que se
  recupere después de actualizar entra una vez más. En planta todavía no hay datos.
- Las pruebas usan un reloj falso para comprobar la pausa, que dos llamadas no se encimen, que los cuatro caminos que
  llegan al Sizer pasen por la compuerta y que el registro de la API dé la misma a los dos clientes. Con el inbox real
  comprueban que un `BatchChange` por las dos vías se guarda una vez.
- Falta repetir contra el simulador la recuperación con un cambio de lote durante una caída, comparando cómo llegan
  `BatchGuid` y `Stage` por callback y por `GetEvents`.
