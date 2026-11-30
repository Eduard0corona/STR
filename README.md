# STR — Sistema de trazabilidad

Backend .NET + PostgreSQL, dashboard React + SignalR. Esta versión simula el flujo completo de la línea.

## Estado

- El frontend se compiló (`npm run build`).
- La solución .NET compila con el SDK de .NET 10 y `dotnet test Str.slnx` pasa completo (requiere Docker).
- Apunta a `net10.0`. Para otra versión, cambia `TargetFramework` en `Directory.Build.props`
  y las versiones en `Directory.Packages.props`.

## Arranque

```bash
docker compose down -v && docker compose up -d   # PostgreSQL limpio (el esquema cambió)
dotnet build Str.slnx
dotnet run --project src/Str.Api                 # http://localhost:5080
cd web && npm install && npm run dev             # http://localhost:5173
```

## Simular el flujo

Abre `http://localhost:5173`. El panel "Simulador de la línea" tiene los pasos en orden:

| Paso | Quién | Qué manda | Qué hace STR |
|---|---|---|---|
| 0 | Operador | Registra el lote esperado | Lo guarda como pendiente. |
| 1 | PLC | Lectura del código de lote | Valida. Si es válido, activa el lote; si no, deja el bin en revisión. |
| 2 | PLC | Peso neto del bin de entrada | Lo asigna a la lectura más antigua sin peso. |
| 3 | Sizer | `PackComplete` de una salida | Registra el pack con su desglose por lote. |
| 4 | PLC | Código y peso del bin de salida | Liga bin con pack y encola el envío al ERP. |

Casos que conviene probar:

- **Lote inválido:** lee un código que no registraste. El bin queda "En revisión" con botones de liberar y rechazar.
- **Idempotencia:** usa "Reenviar el último evento del PLC". STR responde que es duplicado y no crea nada.
- **Orden invertido:** manda el paso 4 antes que el 3. El bin queda "esperando pack" y se liga cuando llega el pack.
- **Caída del ERP:** no aplica aún con el adaptador de log; el outbox ya reintenta con espera creciente.

El paso 3 fabrica un `PackComplete` con la forma documentada del Sizer. Solo existe en desarrollo.

## Usar el simulador de TOMRA en vez del paso 3

En `src/Str.Api/appsettings.json`:

| Clave | Valor | Efecto |
|---|---|---|
| `Sizer:BaseUrl` | `http://<ip>:8001/` | PC del Sizer. |
| `Sizer:CallbackUrl` | URL de STR vista desde esa PC | A dónde manda los eventos el Sizer. |
| `Sizer:SubscribeOnStartup` | `true` | STR se suscribe a los eventos al arrancar. |
| `Traceability:ActivateBatchesInSizer` | `true` | Al validar el primer bin, STR hace `ChangeBatch` en el Sizer. |
| `Traceability:BinOutletIds` | `[1, 2, 3]` | Salidas que llenan bins. Vacío = todas. |

Las dos últimas banderas escriben en el Sizer. Vienen apagadas: enciéndelas solo contra el simulador.

## Supuestos provisionales

Están marcados como PROVISIONAL o PENDIENTE en el código. Cambian cuando responda la planta.

| Tema | Supuesto | Dónde |
|---|---|---|
| Protocolo del PLC | HTTP con JSON a `POST /integrations/plc/events` | `Str.Integrations.Plc` |
| Consecutivo del PLC | Cada evento trae `eventId`; la clave es `station:eventId` | `PlcEventIngestor` |
| Validación de lote | Contra los lotes registrados en STR | `TraceabilityService.OnLotCodeReadAsync` |
| Código de lote en el Sizer | Campo `Name` del lote | `SizerHttpGateway.ChangeBatchAsync` |
| Bin de entrada | Una lectura = un bin; el peso va a la lectura más antigua sin peso | `InboundBin` |
| Bin de salida | El PLC manda la salida; se liga con el pack más antiguo sin bin de esa salida | `TraceabilityService` |
| Cierre de lote | Al llegar `BatchChange` de un lote, se cierran los demás activos | `OnBatchChangedAsync` |
| Operador | Sin usuarios ni roles; el nombre llega en la petición | `Endpoints.MapOperator` |

## Contrato provisional del PLC

```json
{
  "eventId": "1001",
  "type": "LotCodeRead | InboundBinWeighed | OutboundBinWeighed",
  "station": "recepcion",
  "lotCode": "L-001",
  "binCode": "BIN-0001",
  "outletId": 1,
  "weightKg": 381.2,
  "occurredAt": "2026-11-25T18:00:00Z"
}
```

`lotCode` aplica a `LotCodeRead`; `weightKg` a los dos pesajes; `binCode` y `outletId` a `OutboundBinWeighed`.
Respuesta: `{ "accepted": true, "duplicate": false }`.

## Proyectos

| Proyecto | Contenido |
|---|---|
| `Str.Domain` | `Lot`, `InboundBin`, `Pack`, `PackLot`, `OutboundBin` y sus estados. |
| `Str.Application` | `TraceabilityService` (las reglas) y los puertos. |
| `Str.Infrastructure` | EF Core + PostgreSQL, inbox, outbox y sus workers. |
| `Str.Integrations.Sizer` | Cliente de la Web API, parseo de eventos, suscripción. |
| `Str.Integrations.Plc` | Contrato provisional del PLC. |
| `Str.Integrations.Erp` | Adaptador de desarrollo que escribe al log. |
| `Str.Api` | Endpoints, hub de SignalR y workers. |
| `web` | Dashboard con simulador, lotes, bins, packs y envíos. |

## Endpoints

- `POST /integrations/plc/events`, `POST /integrations/sizer/events` — entradas de equipos; guardan en inbox.
- `POST /api/lots`, `POST /api/inbound-bins/{id}/release`, `POST /api/inbound-bins/{id}/reject` — operador.
- `GET /api/overview` — estado para el dashboard.
- `GET /api/sizer/staged-batches`, `GET /api/sizer/outlets` — diagnóstico del Sizer, uso manual.
- `POST /api/sim/pack-complete` — solo en desarrollo.
- `/hubs/monitor` — SignalR. `GET /health`.

## Documentación

Está en [`docs/`](docs/README.md): arquitectura, flujo, glosario, decisiones y preguntas abiertas con la planta.

## Pendientes

1. Verificar el cuerpo real del callback del Sizer (filas `unparsed` en `inbox_messages`).
2. Verificar que `ChangeBatch` acepte solo el nombre del lote.
3. Migraciones en vez de `EnsureCreated`.
4. Adaptador real del PLC y adaptadores de ERP (SAP/Oracle).
5. Usuarios, roles y auditoría. Peso manual del bin de salida.
6. Peso de entrada con su bin en revisión: el peso va a la lectura validada más antigua sin peso, no a la suya.
   Si ya se leyó otro bin válido, cae en ese; si no, se descarta. Los pesos que siguen pueden caer en el bin
   equivocado o perderse. Se resuelve cuando el mecatrónico diga si el PLC espera la validación de STR.
7. Evento abandonado cuando el Sizer no responde: con `Traceability:ActivateBatchesInSizer` encendida, un evento
   que activa un lote se abandona tras 10 intentos (unos 3 min si el Sizer no contesta) y el peso de ese bin puede
   caer en otro. Aparece en el dashboard, pero no se puede reprocesar. Se decide cuando el encargado diga quién crea
   los lotes en el Sizer y qué pasa con la línea si STR cae.
