# Glosario

| Término | Significado | En el código |
|---|---|---|
| STR | El sistema de trazabilidad que desarrollamos. | `Str.*` |
| PLC Rochin | Controlador de la línea, del integrador Rochin. Lee códigos y pesa bins. | `Str.Integrations.Plc` |
| Sizer | Calibradora TOMRA Compac, versión 14. Clasifica la fruta y la reparte en salidas. | `Str.Integrations.Sizer` |
| Lote | Fruta de un mismo origen que entra junta a la línea. | `Lot` |
| Batch | El lote dentro del Sizer. Tiene `Id` (lo asigna el Sizer) y `Guid` (estable). | `SizerBatchId`, `SizerBatchGuid` |
| Bin | Contenedor grande de fruta. Hay bins de entrada (recepción) y de salida (llenos por el Sizer). | `InboundBin`, `OutboundBin` |
| Bin filler | Equipo que llena un bin con la fruta de una salida del Sizer. | — |
| Salida (outlet) | Punto del Sizer por donde sale un producto. | `OutletId` |
| Pack | Lo que el Sizer entrega a una salida hasta completarla. En un bin filler equivale a un bin lleno. | `Pack` |
| PackComplete | Evento del Sizer al cerrar un pack. Trae salida, lotes, conteo y peso. | `PackCompleted` |
| BatchChange | Evento del Sizer cuando el lote nuevo llega a su pesaje. | `OnBatchChangedAsync` |
| Pelota azul | Pelota que se suelta entre lotes; la visión del Sizer la detecta y marca el corte. | — |
| Layout | Configuración del Sizer que define qué producto va a qué salida. | — |
| Variedad | Tipo de fruta configurado en el Sizer. | — |
| Productor (grower) | Origen de la fruta registrado en el Sizer. | — |
| Etapa (stage) | Tramo de la máquina donde corre un lote; vienen anidadas. | — |
| Peso neto | Peso de la fruta sin el bin. Lo entrega automatización ya tarado. | `NetWeightKg` |
| Decigramo | Unidad de peso del Sizer. 10,000 decigramos = 1 kg. | `DecigramsToKg` |
| Inbox | Tabla donde entra todo mensaje antes de procesarse, con clave única. | `inbox_messages` |
| Outbox | Tabla de envíos pendientes hacia el ERP. | `outbox_messages` |
| Idempotencia | Procesar el mismo mensaje dos veces da el mismo resultado que una. | `MessageKey`, `IdempotencyKey` |
| Migración | Cambio versionado del esquema de la base, de EF Core. En planta se aplica antes de desplegar. | `Persistence/Migrations` |
| Pack Printing | Aplicación de etiquetas para cajas. Es de la etapa 2 del proyecto. | — |
