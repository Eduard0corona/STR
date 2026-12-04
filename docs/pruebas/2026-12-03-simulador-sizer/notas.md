# Prueba STR ↔ simulador TOMRA — notas de campo, 2026-12-03

Notas tomadas durante la prueba, paso por paso. El resumen está en [README.md](README.md).
Los archivos `.json` y `.txt` que se citan están en [capturas/](capturas/). Las fotos de pantalla del simulador
(`foto-*.png`) y los logs completos de la API (`api.log`, `api-paso6.log`) se quedaron fuera del repositorio:
las fotos son de software de TOMRA y los logs pesan 1.1 MB. Las líneas de log que importan están citadas aquí.

Laptop: 172.16.50.182/24 (Wi-Fi RED-ROCHIN 2). Simulador: 172.16.50.177:8001.
Commit: 6e96fae. Build 0/0. Tests 100/100. Regla de firewall "STR 5080" (quedó duplicada).

## Paso 1 — Conectividad
- SizerService/GetVersion: HTTP 200, InterfaceVersion 1.12, ProviderVersion 14.0.2023.1214 (01-GetVersion.json)
- SizerService/GetOutlets: HTTP 200, 29 salidas (01-GetOutlets.json)
  - Ids 0–28. SPIL=0 (única con LastDeliveredBatchId=2692 y fruta por minuto 3375).
  - BF1=1, BF2=2, BF3=3 (¿bin fillers?), PTL1–4, TR1–9, TL1–3, VL1–8, RCY=28.
  - OutOfOrder: TR1(6), TR2(9). Unassigned: TL1(10), VL5(22), RCY(28).

## Estado del simulador (fotos 01 y 02)
- Todo cae en SPIL: 3429 FPM, 102.2 %. BF1–BF3 y las demás salidas en 0.
- Size distribution: todos los tamaños (Bor, 96 … 30) en 0 FPM, mapa "defaul", variedad 1.
- Status: Access CONFIG, Grower CSE, Batch 2692 (y 2939), Variety 1 Default. Running, 602 RPM.
- Generación: peso medio 140 g, desv. 20 g, densidad 800 kg/m3, esquema Aleatorio.
- Ninguna de las dos pantallas muestra el tipo de salida (bin filler).

## Foto 03 — pantalla SIZER (12:42)
- Batch actual: 2939, Grower CSE, Variety Default. 599 RPM, 3257 FPM. Productos activos: "Default: Sep. Export (changed)".
- Productos por salida: SPIL=Spill, BF1=Canica, BF2=Tercer(a), BF3=Lacrad(o), PTL1=Desech(o), PTL2=Tercer(a);
  las demás tienen producto de caja (32's C1, 60's C2, 48's C2, 84's C1, 70's C1/C2, 40's C1, 48C1 V, 60's C1 …), Pack "Carton".
- Size Distribution ya muestra fruta: 84 → 1498 FPM (49 %), 70 → 1176 (33 %), 60 → 196 (7 %), 84S 232 (6 %).
- Producto "48's C1 Campo" (Caja Campo) sin salida asignada (None, en rojo).
- Aún no se ve el Pack de Canica/Tercer/Lacrad (lista recortada). Si es Bin, confirma que BF1–BF3 son bin fillers.

## Paso 2 — Arranque de STR (13:4x)
- 1er arranque sin variables en la terminal: migración InitialCreate aplicada (el "fail" de __EFMigrationsHistory es
  normal en base nueva), pero "Suscripción al Sizer desactivada". Se detuvo, se pusieron las variables y se rearrancó
  sin borrar la base.
- 2do arranque: Development, Now listening on http://0.0.0.0:5080. 4 POST Subscribe a 172.16.50.177 → 200
  (210 ms el primero, 10–18 ms los demás, seguidos). Sin "rechazó la suscripción" ni "No se pudo sincronizar".
- Sin recuperación: inbox vacío, no hay cursor (no se llamó GetLastEventId/GetEvents). Esperado.
- Callbacks: 24 POST /integrations/sizer/events en los primeros minutos, todos 200 (9–31 ms), cuerpos de ~1046 bytes.
- Observación: las 4 suscripciones salen una tras otra en <1 s. Revisar contra la regla de 5 s del Sizer.

## Paso 3 — STR ve al simulador
- GET localhost:5080/api/sizer/outlets → 200, 5957 bytes (03-str-outlets.json). STR hizo 1 GET SizerService/api/GetOutlets.
- 29 salidas en ambos. 0 diferencias en Name, Id, LastDeliveredBatchId, productos, Status, MaxRate.
  Solo cambia DeliveredFruitPerMinute de SPIL (3375 → 3335), que es un valor en vivo.
- El Sizer responde con BOM UTF-8 (EF BB BF); STR lo lee sin problema (la diferencia de 3 bytes es el BOM).

## Paso 4 (T1) — primera revisión, antes del cambio de lote (12:50 hora del Sizer)
- 114 eventos en el inbox, todos PackComplete, 0 unparsed, 0 errores, 113 procesados (1 en curso).
- Todos de OutletId 0 (SPIL), BatchId 2692. Ninguno de BF1–BF3. Ningún BatchChange todavía.
- Cuerpo del callback: UN evento por POST, objeto {Id, EventName, EventTime, EventArgs}; EventArgs es un mapa
  con todos los valores como texto. Payload completo: 04-payload-PackComplete.json.
- Campos clave: PackId, BatchId (2692, numérico), BatchGuid, BatchName ("2939" = lo que la pantalla llama "Batch"),
  OutletId/OutletName, PackCount, PackWeightDecigrams, PackTypeName ("Carton"), IsComplete, IsMerged.
  Desglose por lote: BatchIds, BatchGuids, BatchNames, FruitCounts, FruitWeightsDecigrams (plurales).
- EventTime con zona -08:00. Ids de evento empiezan en 1 al suscribirse (12:48:00) y van seguidos: ¿la numeración
  es por suscripción? Relevante para T2 y T3.
- Clave en el inbox: PackComplete:{BatchGuid}:{PackId}, como se esperaba.

## Paso 4 (T1) — segunda revisión, tras pedir el cambio de lote (12:54)
- 208 eventos: 207 PackComplete + 1 BatchStageChanged. 0 errores, 0 pendientes, 0 unparsed.
- BatchStageChanged (inbox 199): {"Id":1, EventTime 12:53:44, EventArgs:{BatchId:"2693", BatchGuid:"52a143c4-…",
  Stage:"Infeed"}}. Clave BatchStageChanged:1:{EventTime}. Payload: 04-payload-BatchStageChanged.json.
  No trae BatchName.
- Su Id es 1, mientras los PackComplete van en ~200: la numeración de ids es por tipo de evento (o por suscripción).
- Sin BatchChange ni BatchChangeStarted todavía. Los packs siguen siendo del lote 2692 / "2939".
- PTL1 (salida 4, "Desecho") empezó a completar packs (24, de ~195 frutas). Payload: 04-payload-PackComplete-PTL1.json.
- BF1–BF3 siguen sin packs.

## Paso 4 (T1) — tercera revisión (12:55–12:56)
- Llegaron los 4 tipos. 0 errores, 0 pendientes, 0 unparsed.
  - BatchStageChanged Id 2, 12:55:44.91, Stage "Weigh bridge", lote 2693.
  - BatchChangeStarted Id 2684, 12:55:45.42, {BatchId 2693, BatchGuid 52a143c4-…, Stage "Weigh bridge"}.
  - BatchChange Id 2688, 12:55:45.71, mismos campos. Payloads: 04-payload-BatchChange*.json.
- BatchChange / BatchChangeStarted tampoco traen BatchName: solo BatchId, BatchGuid, Stage.
- Ids por tipo de evento, con contadores independientes: PackComplete y BatchStageChanged empezaron en 1 hoy;
  BatchChangeStarted y BatchChange van en ~2684–2688. Hipótesis: el contador de un tipo solo avanza mientras hay
  alguien suscrito a ese tipo. Por confirmar con GetLastEventId en T2.
- STR procesó el BatchChange sin error, pero no hizo nada: la tabla lots está vacía (ningún lote registrado en STR),
  y OnBatchChangedAsync ignora lotes creados fuera de STR. Comportamiento esperado con los supuestos actuales.
- Packs del lote nuevo 2693: todavía ninguno (último pack visto, del lote 2692).

## Paso 5 — Packs en STR (12:58 hora del Sizer)
- GET localhost:5080/api/overview → 200, 103 bytes (05-overview.json). lots, inboundBins, packs, outboundBins,
  outbox: vacíos. inboxPending 0, inboxFailed vacío. Tabla packs: 0 filas.
- Esperado: los 242 PackComplete son de SPIL (0) y PTL1 (4), que no están en BinOutletIds [1,2,3]. Ninguno de BF1–BF3.
  No se pudo verificar salida/peso/desglose por lote en un pack de STR.
- Sin eventos nuevos desde el BatchChange: último PackComplete 12:55:14, último evento 12:55:45; a las 12:58 nada.
- Re-suscripción automática a las 12:58 (10 min después del arranque): 4 × (Subscribe 200 + GetLastEventId 200),
  sin GetEvents → el Sizer no tenía eventos posteriores a los que STR ya guardó. No se perdió nada: el Sizer dejó de
  generarlos (¿se detuvo la fruta para el cambio de lote?).
- Callbacks en el log: 232 POST, pero el inbox tiene 246 filas. Revisar si algún POST trae más de un evento.
- received_at llega ~60 ms antes que EventTime en algunos eventos: relojes de las dos PCs desfasados.

## Paso 5 — segunda revisión (12:59:45)
- Volvió la fruta: 18 PackComplete nuevos (inbox 247–264), 0 pendientes, 0 errores. Tabla packs: 0 (SPIL y PTL1).
- Lote nuevo: BatchId 2693, BatchName "2693" (coincide con el id), BatchGuid 52a143c4-…
- Dos packs con fruta de los dos lotes (05-payload-PackComplete-dos-lotes.json):
  - Evento 243, SPIL: PackCount 82, PackWeightDecigrams 112988. BatchIds=2692,2693  BatchNames=2939,2693
    FruitCounts=12,70  FruitWeightsDecigrams=17015,95973. 12+70=82 y 17015+95973=112988: cuadra.
  - Evento 245, PTL1: PackCount 197. FruitCounts=94,103 (=197). FruitWeightsDecigrams=128820,142183 (=271003).
  - Los campos singulares (BatchId, BatchGuid, BatchName) traen el lote MÁS NUEVO (2693); el desglose, los dos,
    en el mismo orden, del más viejo al más nuevo. También vienen en plural BatchGuids, GrowerCodes, VarietyNames, OutletIds.
  - La clave del inbox usa el BatchGuid del lote nuevo.
- El parser de STR (SizerInboxHandler.ToPackCompleted) separa por comas en ese mismo orden: por lectura de código,
  saldría 2 PackLot (12 frutas / 1.702 kg y 70 / 9.597 kg, ya redondeados a gramos). NO verificado de punta a punta: esas salidas no están en BinOutletIds.
- Riesgo: un nombre de lote con coma rompería el desglose (BatchNames se separa por comas).
- Los ids de evento siguen consecutivos después de la pausa (243 tras 242): no hubo reinicio.

## Paso 6 (T2) — Recuperación
- Antes de detener (13:01:19): PackComplete hasta id 296; BatchStageChanged 2; BatchChangeStarted 2684; BatchChange 2688.
- Apagado: último callback en vivo = evento 314 (13:01:54.94, inbox 318). api.log termina en un callback normal:
  NO aparece UnSubscribe ni "Application is shutting down". Con Ctrl+C sobre `dotnet run | Tee-Object` se corta la
  tubería: o no se dio de baja, o sí y el log no lo alcanzó a escribir. Lo que siguió indica que el Sizer siguió suscrito.
- STR estuvo caído ~13 s (13:01:55 → 13:02:07). El operador no cambió de lote en ese lapso.
- Arranque (api-paso6.log), con BinOutletIds = [1,2,3,4]:
  - PackComplete: Subscribe → GetLastEventId → GetEvents → "Recuperados 6 eventos PackComplete del Sizer".
  - Los otros 3 tipos: Subscribe → GetLastEventId, sin GetEvents (no hubo eventos nuevos de esos tipos).
  - El log oculta la query (GetEvents?*): .NET redacta la query string. X y Y no se ven.
  - Por el código (SizerEventRecovery): X = cursor = 314 (último id recibido), Y = GetLastEventId = 320.
- Inbox: eventos 315–320 guardados a las 13:02:07.82 (filas 320–325) → el evento Y=320 SÍ quedó guardado.
  El evento X=314 ya estaba (fila 318, por callback).
- Hueco de identidad en la fila 319, justo antes de los recuperados: un insert rechazado por clave repetida.
  Lo más probable: GetEvents devolvió también el 314 → GetEvents incluye sus DOS extremos. Inferido de los huecos,
  no observado directamente (la query no sale en el log y no se llamó GetEvents a mano).
- EventTime de los recuperados por GetEvents viene SIN fracción de segundo ("13:01:57-08:00"); por callback viene con
  7 decimales. Para PackComplete no importa (clave BatchGuid:PackId), pero para los demás tipos la clave es
  {EventName}:{Id}:{EventTime}: el mismo evento por callback y por GetEvents tendría claves distintas → duplicado.
- Primer callback tras el arranque: 5103 bytes (~5 eventos en un solo POST). Le siguen 5 inserts rechazados
  (hueco de filas 326–330). El Sizer guardó los callbacks que no pudo entregar y los mandó juntos al volver STR;
  eran los mismos 316–320 ya recuperados. Explica también 232 POST vs 246 filas antes.
- Resultado: ids PackComplete 1–348 todos presentes, sin repetidos. Nada perdido ni duplicado.

## Paso 5 — cierre con PTL1 como bin
- /api/overview (06-overview-con-PTL1.json): 11–12 packs de PTL1 (salida 4, "Desecho"), con outletId, outletName,
  productName, fruitCount, sizerWeightKg y lots [{sizerBatchId 2693, batchName "2693", fruitCount, weightKg}].
- Incluye el pack 2655977 (evento 316), recuperado por GetEvents: lo recuperado sí pasa al dominio.
- Peso: STR redondea a gramos (270059 dg → 27.006 kg). fruitCount = PackCount en todos.
- No quedó en STR ningún pack con dos lotes: los dos que hubo llegaron antes de agregar la salida 4.
- binCode null (no hay PLC). lots en STR vacío.

## Paso 7 (T3) — Suscripción repetida (revisión 13:14)
- Re-suscripción automática ~13:12 (api-paso6.log, línea 2707): 4 × (Subscribe 200 + GetLastEventId 200), sin GetEvents.
  Es la segunda re-suscripción de la prueba (la primera, 12:58, en api.log, igual de limpia).
- Callbacks: 260 antes de la re-suscripción, 58 después.
- Inbox desde el arranque (filas 331–687): 357 filas, 0 huecos. Cada insert rechazado deja un hueco (comprobado en el
  paso 6, filas 319 y 326–330), así que 0 huecos = ningún evento llegó dos veces.
- PackComplete ids 1–677: 677 filas, 677 distintos. 0 pendientes, 0 errores.
- Conclusión: tras volver a suscribirse con el mismo callbackUri, cada evento llega UNA vez. Tampoco hubo doble envío
  por la posible suscripción vieja que quedó al detener STR sin UnSubscribe.
- Solo se observó con PackComplete: no hubo cambio de lote durante este paso.

## Paso 8 (T4) — ChangeBatch con solo el nombre (confirmado por el usuario: "Adelante")
- 14:15:33 (laptop) / 13:15:33 (Sizer): POST SizerService/api/ChangeBatch {"Name":"L-PRUEBA","AvoidLayoutChange":true}
  → respuesta "2694" (con BOM dentro del texto). ACEPTADO: el Sizer acepta ChangeBatch con solo Name. (08-ChangeBatch.txt)
- 13:15:34.45: llega a STR BatchStageChanged Id 3 {BatchId 2694, BatchGuid 27209854-487b-4ca2-9cb0-b51500da82b5, Stage Infeed}.
  Mismo id que respondió ChangeBatch.
- 7 s después, GetCurrentBatches (una vez, 08-GetCurrentBatches.json): solo lista el 2693 (Name "2693", Grower CSE,
  Variety Default, Layout "Sep. Export", AvoidLayoutChange true, EndTime año 0001). El 2694 todavía no aparece:
  está en infeed; el lote anterior tardó 2 min de Infeed a Weigh bridge / BatchChange.
- 13:17:34.47 BatchStageChanged Id 4 (2694, Weigh bridge); 13:17:35.49 BatchChangeStarted Id 2685; 13:17:35.70
  BatchChange Id 2689 {BatchId 2694, BatchGuid 27209854-…}. El BatchChange trae el MISMO id que devolvió ChangeBatch.
  (08-payloads-BatchChange-y-pack-dos-lotes.json)
- Lo heredado, visto en los PackComplete del 2694 (sin volver a llamar al Sizer): BatchName "L-PRUEBA", GrowerCodes CSE,
  VarietyNames Default, mismos productos por salida (Spill en SPIL, Desecho en PTL1) → no cambió la asignación.
  El layout no se confirmó por API (no se repitió GetCurrentBatches); el del lote anterior era "Sep. Export".
- STR: lots sigue vacío (L-PRUEBA no está registrado en STR); BatchChange procesado sin error y sin efecto. Esperado.
- Desglose por lote verificado de punta a punta en STR (pack 2656436, PTL1, inbox 790 → packs.id 137):
  Sizer: PackCount 197, 271594 dg, FruitCounts 177,20, FruitWeightsDecigrams 243824,27770.
  STR:   fruit_count 197, 27.159 kg; pack_lots 2693/"2693" 177 fruta 24.382 kg + 2694/"L-PRUEBA" 20 fruta 2.777 kg.
- 0 pendientes, 0 errores, 0 inserts rechazados durante el cambio de lote.
