# Prueba STR ↔ simulador TOMRA, 3 de diciembre de 2026

Primera prueba en planta de la comunicación entre STR y el simulador del Sizer. Responde T1, T3 y T4 de
[preguntas-abiertas.md](../../preguntas-abiertas.md); T3 solo con `PackComplete`. T2 queda indicada, pero sin
confirmar. Las notas paso por paso están en [notas.md](notas.md) y los payloads capturados en [capturas/](capturas/).

## Entorno

| | |
|---|---|
| Código | `main` en `6e96fae` (incluye la corrección del cursor del Sizer) |
| Red | Laptop `172.16.50.182`, simulador `172.16.50.177:8001`, misma red /24 |
| Simulador | Sizer `14.0.2023.1214`. SizerService 1.12, SizerEventService 1.2 |
| Banderas | `Sizer:SubscribeOnStartup` encendida solo en la terminal. `ActivateBatchesInSizer` apagada |
| Salidas | 29 (ids 0–28). SPIL = 0, BF1–BF3 = 1–3, PTL1 = 4 … RCY = 28. TR1 y TR2 fuera de servicio |
| `BinOutletIds` | `[1,2,3]`; desde el paso 6, `[1,2,3,4]` |

BF1–BF3 tienen los productos Canica, Tercera y Lacrado: probablemente son los bin fillers, pero no se confirmó
(pregunta E13). No les llegó fruta en toda la prueba, así que se agregó PTL1 (salida 4, "Desecho") como bin, solo para
poder ver packs en STR. PTL1 no es un bin filler.

Antes de la prueba: build sin avisos ni errores, 100 de 100 pruebas.

## Resultado por paso

| Paso | Resultado |
|---|---|
| 1. Conectividad | Bien. `GetVersion` y `GetOutlets` responden JSON, con BOM UTF-8. |
| 2. Arranque de STR | Bien al segundo intento: el primero arrancó sin las variables en la terminal y no se suscribió. Escucha en `0.0.0.0:5080`; 4 `Subscribe` con 200. |
| 3. STR ve al simulador | Bien. `/api/sizer/outlets` es igual a `GetOutlets`: 29 salidas, 0 diferencias. |
| 4. Llegan los eventos (T1) | Bien. Llegan los 4 tipos, ninguno `unparsed`, sin errores. |
| 5. Packs en STR | Bien, con PTL1 como bin. Salida, producto, fruta, peso y desglose por lote correctos. |
| 6. Recuperación (T2) | Bien. 6 eventos recuperados, nada perdido ni repetido. Ver hallazgo 1. |
| 7. Suscripción repetida (T3) | Bien. Cada evento llega una vez. Solo se vio con `PackComplete`. |
| 8. `ChangeBatch` con solo el nombre (T4) | Bien. Aceptado; el `BatchChange` trae el mismo id. |

## T1: cuerpo del callback

Un objeto por evento, con `EventArgs` como mapa y **todos los valores en texto**:

```json
{"Id":1,"EventName":"PackComplete","EventTime":"2026-12-03T12:48:00.0341815-08:00",
 "EventArgs":{"PackId":"2655663","BatchId":"2692","OutletId":"0","OutletName":"SPIL",
  "PackCount":"83","PackWeightDecigrams":"113081","PackTypeName":"Carton","IsComplete":"True",
  "BatchGuid":"ff800531-1de5-f111-a84c-4c5262b4736d","BatchName":"2939",
  "BatchIds":"2692","BatchNames":"2939","FruitCounts":"83","FruitWeightsDecigrams":"113081", "…": "…"}}
```

- A veces el Sizer junta varios eventos en un solo POST: 232 POST para 246 eventos, y tras el reinicio uno de 5103
  bytes. El parser de STR lo maneja.
- `BatchName` es lo que la pantalla del Sizer llama "Batch" (`2939`). `BatchId` es otro número (`2692`).
- Los ids de evento llevan un contador independiente por tipo: `PackComplete` fue de 1 a 677, `BatchStageChanged` de
  1 a 4 y `BatchChange` de 2688 a 2689.

**Pack con fruta de dos lotes.** El desglose viene en listas separadas por comas, del lote más viejo al más nuevo. Los
campos en singular (`BatchId`, `BatchGuid`, `BatchName`) traen solo el lote más nuevo.

```
BatchIds=2693,2694  BatchNames=2693,L-PRUEBA  FruitCounts=177,20  FruitWeightsDecigrams=243824,27770
PackCount=197  PackWeightDecigrams=271594
```

STR lo registró así: pack de 197 frutas y 27.159 kg; lote 2693 con 177 frutas y 24.382 kg, y lote 2694 "L-PRUEBA" con
20 frutas y 2.777 kg.

**Eventos de lote.** `BatchChange`, `BatchChangeStarted` y `BatchStageChanged` traen solo esto, **sin el nombre del
lote**:

```json
{"BatchId":"2694","BatchGuid":"27209854-487b-4ca2-9cb0-b51500da82b5","Stage":"Weigh bridge"}
```

La secuencia de un cambio de lote es `BatchStageChanged` "Infeed", unos 2 minutos después `BatchStageChanged`
"Weigh bridge", y alrededor de un segundo después (0.8 s en el primer cambio, 1.2 s en el segundo) `BatchChangeStarted`
y `BatchChange`.

## T2: recuperación

STR estuvo apagado unos 13 segundos.

- Al arrancar, para `PackComplete`: `Subscribe`, `GetLastEventId`, `GetEvents` y "Recuperados 6 eventos PackComplete
  del Sizer". Los otros tres tipos no llamaron a `GetEvents` porque no tenían eventos nuevos.
- El log oculta la query (`GetEvents?*`). Por el código, `from` = 314 (el último recibido) y `to` = 320.
- El evento 320 quedó guardado. El 314 ya estaba, recibido por callback. Justo antes de los recuperados hay un insert
  rechazado por clave repetida, así que lo más probable es que `GetEvents` también devolviera el 314, es decir, que
  **incluye sus dos extremos**. Es una inferencia, no se vio directamente.
- Lo recuperado sí llega al dominio: el pack 2655977, recuperado por `GetEvents`, aparece en `/api/overview`.

## T3: suscripción repetida

Hubo dos re-suscripciones automáticas, a las 12:58 y a las 13:12 (hora del simulador). En cada una, 4 `Subscribe` y
4 `GetLastEventId`, todos con 200. Después llegaron 357 eventos sin ningún insert rechazado: cada evento llega una
sola vez. Solo se observó con `PackComplete`.

## T4: `ChangeBatch` con solo el nombre

`ChangeBatch` con `{"Name":"L-PRUEBA","AvoidLayoutChange":true}` respondió `2694`, es decir, aceptado. Los tres eventos
de lote siguientes llegaron con `BatchId` 2694.

En los packs del lote nuevo se ve lo que heredó: grower CSE, variedad Default y los mismos productos por salida. El
layout no se confirmó por la API: `GetCurrentBatches`, 7 segundos después, todavía mostraba solo el lote anterior, con
layout "Sep. Export".

## Hallazgos

1. **Riesgo de procesar dos veces.** `GetEvents` devuelve `EventTime` sin fracción de segundo (`13:01:57-08:00`); el
   callback, con 7 decimales. La clave `{EventName}:{Id}:{EventTime}` cambia según la vía, así que un `BatchChange`
   recibido por callback y por `GetEvents` se procesaría dos veces. `PackComplete` no se afecta porque su clave es
   `{BatchGuid}:{PackId}`. No ocurrió en la prueba, pero no es raro: por el hallazgo 3, si el Sizer reenvía igual los
   eventos de lote, cada `BatchChange` ocurrido mientras STR está caído llegaría por las dos vías. Con
   `ActivateBatchesInSizer` apagada no tiene efecto; encendida, el repetido cierra los demás lotes activos.
   Corregido después de la prueba ([ADR 0014](../../decisiones/0014-llamadas-y-claves-del-sizer.md)).
2. Al detener STR con Ctrl+C no quedó ningún `UnSubscribe` en el log: `dotnet run | Tee-Object` corta la salida. No se
   supo si STR se dio de baja. No causó envíos dobles.
3. El Sizer guarda los callbacks que no pudo entregar y los manda juntos cuando STR vuelve. El inbox descartó los que
   ya se habían recuperado.
4. **Rompe la regla de 5 segundos del Sizer.** STR manda las 4 suscripciones (y los 4 `GetLastEventId`, más
   `GetEvents` si hace falta) seguidas, en menos de un segundo, al arrancar y cada 10 minutos. Al apagar manda los 4
   `UnSubscribe` igual de seguidos (`SizerSubscriptionWorker`). Corregido después de la prueba
   ([ADR 0014](../../decisiones/0014-llamadas-y-claves-del-sizer.md)).
5. Los eventos de lote no traen el nombre: una regla que dependa del nombre tiene que obtenerlo de otra parte.
6. Un nombre de lote con coma rompería el desglose, porque `BatchNames` se separa por comas.
7. El log de `HttpClient` oculta la query string, así que no se ven `from` y `to` de `GetEvents`.
8. Los relojes de las dos PCs no coinciden: algunos eventos se reciben unos 60 ms "antes" de su `EventTime`.
9. STR redondea el peso a gramos (270059 decigramos → 27.006 kg).
10. Siete segundos después de `ChangeBatch`, el lote nuevo todavía no aparecía en `GetCurrentBatches`. STR busca ahí
    el lote por nombre antes de llamar a `ChangeBatch`, así que un reintento en esa ventana no lo encontraría y
    volvería a llamar a `ChangeBatch` con el mismo nombre. Importa antes de encender `ActivateBatchesInSizer`.

## Pendiente

- Confirmar qué salidas son bin fillers (pregunta E13) y repetir el paso 5 con fruta en BF1–BF3.
- Confirmar con una llamada directa si `GetEvents` incluye sus extremos.
- Repetir la recuperación con un cambio de lote durante una caída, para ver la corrección del hallazgo 1 contra el
  simulador, y comparar cómo llegan `BatchGuid` y `Stage` por callback y por `GetEvents`. Los hallazgos 1 y 4 se
  corrigieron después de la prueba (ADR 0014).
- Probar la activación desde STR con `ActivateBatchesInSizer` encendida, que hoy solo se probó llamando a
  `ChangeBatch` a mano.

El simulador quedó en el lote "L-PRUEBA".
