# API del Sizer: endpoints y uso en STR

Tomado de la especificación OpenAPI del simulador (`http://localhost:8001/<Servicio>/api/help/`), 25 de noviembre de 2026.
Resumen propio para el proyecto. La documentación original es confidencial de TOMRA: no subir a repositorios compartidos con terceros.

Base de cada servicio: `http://<ip>:8001/<Servicio>/api/`

| Servicio | Versión | Endpoints |
|---|---|---|
| SizerService | 1.12 | 120 |
| SizerEventService | 1.2 | 5 |
| SizerLongPollingEventService | 1.2 | 3 |
| OrderService | 1.0 | 20 |
| UserDataService | 1.4 | 20 |

## 1. Los que STR usa en la etapa 1

Hoy el código solo llama a ocho de ellos (sección 6). Los demás de esta sección están previstos para la etapa 1.

### Eventos (SizerEventService)

| Método | Ruta | Entrada | Salida | Para qué |
|---|---|---|---|---|
| POST | `/Subscribe` | `{eventName, callbackUri}` | boolean | Registrar la URL de STR para recibir un evento. |
| POST | `/UnSubscribe` | `{eventName, callbackUri}` | boolean | Darse de baja al apagar STR. |
| GET | `/GetLastEventId` | `?event=` | int64 | Saber el último id al arrancar. |
| GET | `/GetEvents` | `?event=&from=&to=` | ServiceEvent[] | Recuperar eventos perdidos tras una caída. |
| GET | `/GetVersion` | | ServiceVersion | Verificar compatibilidad. |

### Respaldo (SizerLongPollingEventService)

| Método | Ruta | Entrada | Salida | Para qué |
|---|---|---|---|---|
| GET | `/GetNewEvents` | `?event=&since=` | LatestServiceEventsList | Alternativa si el callback no es posible. Bloquea hasta 10 s. |

### Lotes y estado (SizerService)

| Método | Ruta | Entrada | Salida | Para qué |
|---|---|---|---|---|
| POST | `/AddBatch` | Batch | | Encolar el lote validado. |
| POST | `/StartNextBatchInQueue` | | int32 (id, o -1) | Activar el siguiente lote de la cola. |
| POST | `/ChangeBatch` | Batch | int32 (id, o -1) | Activar un lote directo, sin cola. |
| POST | `/FinishBatch` | `{batchId}` | | Cerrar el lote. |
| GET | `/GetStagedBatches` | | BatchStaging | Estado completo de lotes por etapa. Preferido sobre los demás. |
| GET | `/GetQueuedBatches` | | Batch[] | Ver la cola antes de encolar, para no duplicar. |
| GET | `/GetCurrentBatches` | | Batch[] | Lotes activos (puede haber más de uno). |
| GET | `/GetBatch` | `?batch=` | Batch | Consultar un lote por id. |
| GET | `/GetOutlets` | | Outlet[] | Salidas, producto y último lote entregado por salida. |
| GET | `/GetVersion` | | ServiceVersion | Verificar compatibilidad. |
| GET | `/GetMachineName`, `/GetSerialNo` | | string | Identificar la máquina y prueba de vida. |

### Catálogos para validar antes de crear un lote (SizerService)

| Método | Ruta | Entrada | Salida |
|---|---|---|---|
| GET | `/GetAllGrowers` | | Grower[] |
| GET | `/GetVarietyNames` | | string[] |
| GET | `/GetVarietyByName` | `?name=` | Variety |
| GET | `/GetLayouts` | `?variety=` | Layout[] |

## 2. Los que dependen de respuestas pendientes

| Método | Ruta | Cuándo haría falta |
|---|---|---|
| POST | `/SetBatchDetails` | Si el código de lote del ERP va en los comentarios del lote. |
| POST | `/AddGrower` | Si STR debe dar de alta productores que no existen en el Sizer. |
| POST | `/RemoveNextBatchInQueue`, `/ClearBatchQueue` | Si STR corrige la cola cuando se rechaza un bin. |
| POST | `/RaiseAlarm` | Si STR debe avisar en la pantalla del Sizer (lote rechazado). |
| GET | `/SecondsToBallArrivingOnLastBatchChange` | Si se quiere registrar el tiempo de la pelota azul. |
| GET | `/GetBatchesAtOutlet` | Si hay que resolver qué lotes hay en una salida fuera del evento. |
| GET | `/GetProduct`, `/GetProductAtOutlet` | Si se necesita más detalle del producto que el nombre que trae el evento. |
| GET | `/GetMachineTonnesPH`, `/GetMachineTotalFPM`, `/GetMachinePacksPH`, `/GetOutletsFPM` | Si el dashboard muestra ritmo de la línea. No consultar a menos de 5 s. |
| | OrderService (20 endpoints) | Solo si la planta trabaja con órdenes en el Sizer. |
| | UserDataService (20 endpoints) | Etapa 2: Pack Printing lee campos de la categoría `Ticket`. |

## 3. Los que STR no debe tocar

Cambian la operación de la máquina y son del operador del Sizer:

- Layouts y productos: `ActivateLayout`, `CreateLayout`, `UpdateLayout`, `DeleteLayout`, `ActivateProducts`, `AddProduct`, `UpdateProduct`, `DeleteProduct`, `RemoveProduct`, `ChangeProductAtOutlet`, y los de Next Available Outlet.
- Salidas: `CycleOutlet`, `ResetOutlet`, `SetOutletEnabled`, `SetOutletOutOfOrder`, `SetOutletGroup`, `SetOutletsMaxRateSquareCMPerMinute`.
- Lotes en bloque: `ClearBatches`, `FinishAllBatches`, `ReactivateAllBatches`, `ReactivateBatch`, `ForceChangeOnStage`, `AddBatches`, `AddBatchLanes`, `ChangeBatchByLane`, y las variantes por grupo de carriles.
- Muestreo, empacadores y peso equivalente: `SetSamplingConfiguration`, `SetTotalNumberOfOutletPackers`, `SetCurrentCartonEquivalentWeight`.
- `RaiseEvent`, `FlushTotals`, `UpdateGrower`, `DeleteGrower`, `AddGrowers`.

El resto de SizerService son lecturas de métricas por carril, etiquetas, muestreo y empacadores que no aportan a la trazabilidad.

## 4. Estructuras que usamos

**ServiceEvent**: `Id` (int64), `EventName`, `EventTime`, `EventArgs` (mapa texto → texto).

**LatestServiceEventsList**: `Events` (ServiceEvent[]), `LatestEventIdProcessed` (int64).

**Batch**: `Id` (int32, lo asigna el Sizer), `Guid`, `Name`, `GrowerCode`, `VarietyId`, `VarietyName`, `LayoutId`, `LayoutName`, `SizingProfileName`, `TotallingVariety`, `TotallingVarietyCode`, `SampleName`, `VisionMap`, `StartTime`, `EndTime`, `IsFinalized`, `Comments` (string[]), `LaneGroups`, `AvoidLayoutChange`, `OverrideLayoutConflicts`, `AvoidSavingOldLayouts`, `CyclePackIds`.

**BatchStaging**: `Stages` (Stage[]), `CommentTitles` (string[]), `Batches` (Batch[]).

**Stage**: `Name`, `Type`, `LaneGroup`, `CurrentBatch` (int32), `PendingBatches` (int32[]).

**Outlet**: `Id`, `Name`, `Status`, `CurrentProductId`, `PendingProductId`, `LastDeliveredBatchId`, `MaxRateSquareCMPerMinute`, `DeliveredFruitPerMinute`.

**Grower**: `Code`, `Name`, `TraceabilityId` y datos de contacto.

**ArgumentFault** (error 400): `Message`, `Name`, `Value`.

## 5. Lo que la especificación no dice

- El cuerpo exacto del POST que el Sizer hace a `callbackUri`. Ya se capturó (abajo).
- Si el Sizer acepta un `callbackUri` con un tramo más al final, la clave del callback de STR (ADR 0025). Es una URL
  común, pero falta probarlo con el simulador y con el Sizer real.
- Si el Sizer reemplaza la URL de un evento al suscribirse con otra, o guarda las dos. Importa al cambiar la clave del
  callback si el `UnSubscribe` del apagado no se completó (ADR 0025).
- Ningún endpoint relaciona un bin físico con un pack. Ese dato solo puede venir del PLC.
- No hay endpoint para enviar el Pack complete por Modbus.

### Lo que se vio con el simulador (3 de diciembre de 2026)

Detalle y payloads en [pruebas/2026-12-03-simulador-sizer](../pruebas/2026-12-03-simulador-sizer/README.md).

- **Callback (T1):** cada evento es un objeto `{Id, EventName, EventTime, EventArgs}`, y `EventArgs` es un mapa con
  todos los valores en texto. A veces el Sizer junta varios eventos en un solo POST, y cuando STR vuelve de una caída
  le manda juntos los que no pudo entregar.
- **`PackComplete`:** el desglose por lote viene en `BatchIds`, `BatchNames`, `FruitCounts` y
  `FruitWeightsDecigrams`, listas separadas por comas en el mismo orden, del lote más viejo al más nuevo. `BatchId`,
  `BatchGuid` y `BatchName` traen solo el lote más nuevo. `BatchName` es lo que la pantalla llama "Batch".
- **Eventos de lote:** `BatchChange`, `BatchChangeStarted` y `BatchStageChanged` traen solo `BatchId`, `BatchGuid` y
  `Stage`, sin el nombre. `BatchChange` llega cuando el lote nuevo pasa al pesaje ("Weigh bridge"), unos 2 minutos
  después de entrar al infeed.
- **Ids de evento:** cada tipo lleva su propio contador.
- **`GetEvents` (T2):** devuelve `EventTime` sin fracción de segundo; el callback, con 7 decimales. Lo más probable es
  que incluya sus dos extremos, pero no se vio directamente.
- **Suscripción repetida (T3):** volver a suscribirse con el mismo `callbackUri` no duplica los envíos. Solo se vio
  con `PackComplete`.
- **`ChangeBatch` (T4):** acepta solo `Name` y `AvoidLayoutChange = true`, y responde el id del lote nuevo. El
  `BatchChange` posterior trae ese mismo id.

`SizerEventParser` reconoce este formato. También acepta otras formas por si el Sizer real difiere del simulador: una
lista de eventos, la respuesta de long polling (`Events`), un objeto con una sola propiedad que envuelve al evento, y
`EventArgs` como lista de pares `Key`/`Value`. Lo que no reconoce se guarda en el inbox como `unparsed`, para
revisarlo sin perderlo.

## 6. Cómo lo usa STR hoy

| Uso | Endpoints | Cuándo | Bandera |
|---|---|---|---|
| Suscripción y recuperación | `Subscribe`, `UnSubscribe`, `GetLastEventId`, `GetEvents` | Al arrancar, cada `Sizer:ResubscribeMinutes` (10 min) y al apagar | `Sizer:SubscribeOnStartup` |
| Activar un lote | `GetCurrentBatches`, `ChangeBatch` | Al validar o liberar el primer bin de un lote pendiente, y al liberar un bin de un lote cerrado, que lo reabre | `Traceability:ActivateBatchesInSizer` |
| Diagnóstico manual | `GetStagedBatches`, `GetOutlets` | Solo cuando alguien llama a `/api/sizer/...` | — |

El panel «Eventos del Sizer» del dashboard (`GET /api/sizer-events`) no está en la tabla porque no llama al Sizer: lee
los eventos que ya están en el inbox y, para cada `PackComplete`, busca en la base si quedó como pack.

Las dos banderas vienen apagadas. Con ellas apagadas, STR no llama al Sizer salvo por el diagnóstico manual.

- **Suscripción** (`SizerSubscriptionWorker`, con la recuperación en `SizerEventRecovery`): se suscribe a cada evento
  de `Sizer:Events` con su nombre exacto y pide con `GetEvents` lo que haya después del cursor de la recuperación. Si
  el Sizer va por detrás del cursor, supone que reinició su numeración y pide desde 0. El inbox descarta lo repetido.

  El cursor es propio, uno por tipo de evento (`inbox_recovery_cursors`), y marca hasta dónde no hay huecos
  ([ADR 0017](../decisiones/0017-recuperacion-sin-callback.md)):
  - Empieza antes de la primera suscripción, en el último id del Sizer, así que no trae el historial. Con el callback
    bloqueado, los eventos entran igual por la recuperación.
  - Avanza con lo que trae `GetEvents`, hasta el mayor id devuelto. Tras una caída larga el hueco se pide por tramos
    de `Sizer:RecoveryBatchSize` ids (200), con la pausa mínima entre uno y otro, y el cursor se guarda tras cada tramo:
    una sola respuesta con todo el hueco podía pasar del timeout de 15 s, y repetirse sin avanzar en cada
    sincronización. El cursor queda en el mayor id que llegó y el siguiente tramo empieza ahí, así que no salta nada
    aunque `GetEvents` dejara fuera sus extremos (T2) o recortara una respuesta. Un tramo que no trae nada nuevo
    (un salto en la numeración o una respuesta vacía pasajera) se vuelve a pedir desde el mismo id con el doble de
    ids, hasta cubrir el hueco: no se saltan ids que nadie vio, y un salto no detiene la recuperación.
  - Avanza con lo que el callback entregó seguido del cursor, porque cada tipo lleva su propio contador
    consecutivo. Con el callback bien, no se le pide al Sizer lo que ya llegó, y ante el primer hueco se pide.
  - No es el último evento recibido, porque un solo callback lo adelantaría por encima de los que faltan.
  - Tras un reinicio de la numeración sigue a la nueva, así que solo se pide desde 0 una vez.

  Los eventos de cada respuesta se guardan en orden de id, porque no está confirmado en qué orden los devuelve
  `GetEvents`. Si `Sizer:CallbackUrl` apunta a localhost y el Sizer está en otra máquina, la vista Técnico lo marca en
  rojo mientras no llegue nada por el callback, y el log lo avisa al arrancar.

  **Límite que queda:** si el Sizer reinicia su numeración mientras STR está caído, y para cuando STR vuelve la
  numeración nueva ya alcanzó o rebasó el cursor de la recuperación, STR no ve los eventos de la numeración nueva hasta
  ese id. Si lo alcanzó justo, no pide nada y se pierde toda la numeración nueva; si lo rebasó, pide desde ese id y se
  pierden los anteriores. Por el id solo no se distingue de un Sizer que siguió contando; habría que comparar
  el `EventTime` del evento con ese id. La prueba del simulador indica que `GetEvents` incluye sus extremos (T2),
  pero falta confirmarlo con una llamada directa. Además, `GetEvents` devuelve `EventTime` sin fracción de segundo
  (no se sabe si redondea o trunca), así que la comparación tendría que hacerse al segundo.

  **Clave de los eventos de lote** ([ADR 0014](../decisiones/0014-llamadas-y-claves-del-sizer.md)): como `GetEvents`
  quita la fracción de segundo de `EventTime`, una clave con la hora cambiaba según el evento llegara por callback o
  por recuperación, y al volver de una caída el Sizer reenvía los callbacks pendientes (se vio con `PackComplete`).
  Por eso los eventos que traen `BatchGuid` usan `{EventName}:{Id}:{BatchGuid}`: `BatchChange` y
  `BatchChangeStarted` salen una vez por lote. `BatchStageChanged`, que sale una vez por etapa, lleva también `Stage`.
  Un `BatchGuid` en ceros no cuenta. Sin `BatchGuid` se usa la hora al segundo, en UTC; ninguno de los eventos de
  `Sizer:Events` cae ahí. Supuesto por confirmar: que `BatchGuid` y `Stage` llegan igual por `GetEvents`. Con
  `PackComplete` se vio para `BatchGuid`; ningún evento de lote ha llegado todavía por esa vía.
- **Una llamada a la vez** (`SizerCallGate`, ADR 0014): las llamadas de los dos clientes, SizerService y
  SizerEventService, pasan por una sola compuerta. Sale una a la vez y la siguiente espera
  `Sizer:MinSecondsBetweenCalls` (5 s; STR no arranca con menos) desde que terminó la anterior. Con 4 eventos, una
  sincronización tarda de 40 a 60 s, y al apagar los 4 `UnSubscribe` tardan unos 20 s; el host espera lo necesario.
- **Activación**: busca el lote por nombre en `GetCurrentBatches` y lo reutiliza si ya existe. Si no, llama a
  `ChangeBatch` con solo `Name` y `AvoidLayoutChange = true`, que el simulador acepta (T4).
  Corre dentro de la transacción de quien activa el lote, y lo que pasa si el Sizer falla depende de por dónde entra:
  - **Lectura del PLC** (inbox): el evento se reintenta cada 2 s, pero cada llamada al Sizer espera su turno en
    `SizerCallGate`, así que no bajan de 5 s. Siguen siendo llamadas en ciclo: tras 10 intentos el evento queda fuera. Mientras espera, la transacción
    del evento sigue abierta y la cola del inbox se detiene.
  - **Liberación de un bin** (endpoint del operador): no hay reintento. Si el Sizer rechaza o responde con error, el
    operador recibe un 400. Si vence por timeout, recibe un 500, y el Sizer pudo haber aplicado el `ChangeBatch` de
    todos modos. El siguiente intento busca el lote por nombre en `GetCurrentBatches`, pero en la prueba del
    simulador el lote nuevo no aparecía ahí 7 segundos después de `ChangeBatch` (seguía en el infeed; el
    `BatchChange` llegó 2 minutos después). Un reintento en esa ventana no lo encontraría y volvería a llamar a
    `ChangeBatch` con el mismo nombre; no se probó qué hace el Sizer en ese caso.

  Es un pendiente de diseño (README, «Pendientes»; [ADR 0010](../decisiones/0010-reintentos-y-fallas.md)) que hay
  que resolver antes de encender la bandera.

  **Reabrir un lote lo vuelve a activar.** Liberar un bin de un lote cerrado lo reabre, y STR llama a `ChangeBatch`
  con ese lote, que cambia de lote en toda la máquina. El Sizer regresa al lote viejo mientras pasa fruta del que
  estaba corriendo; el `BatchChange` siguiente cierra ese lote en STR, sus bins quedan en revisión con «Lote ya
  cerrado» y su fruta se atribuye en el Sizer al lote viejo. También hay que resolverlo antes de encender la bandera.
