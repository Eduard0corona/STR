# Integración con el PLC Rochin

**Estado: provisional.** El protocolo real no está definido (preguntas M1 a M9 en
[preguntas-abiertas.md](../preguntas-abiertas.md)). Para simular el flujo se usa HTTP con JSON.
Cuando se defina el protocolo real, solo cambia el proyecto `Str.Integrations.Plc`.

## Contrato provisional

`POST /integrations/plc/events`

```json
{
  "eventId": "1001",
  "type": "LotCodeRead",
  "station": "recepcion",
  "lotCode": "L-001",
  "binCode": "BIN-0001",
  "outletId": 1,
  "weightKg": 381.2,
  "occurredAt": "2026-11-25T18:00:00Z"
}
```

| Campo | Aplica a | Notas |
|---|---|---|
| `eventId` | todos | Obligatorio. Consecutivo o id único del PLC. |
| `type` | todos | `LotCodeRead`, `InboundBinWeighed` u `OutboundBinWeighed`. |
| `station` | todos | Obligatorio. Estación que generó el evento. |
| `lotCode` | `LotCodeRead` | Código leído en recepción. |
| `weightKg` | los dos pesajes | Peso neto en kilogramos. |
| `binCode` | `OutboundBinWeighed` | Código único del bin de salida. |
| `outletId` | `OutboundBinWeighed` | Salida del Sizer que llenó el bin. **Supuesto por confirmar (M6).** |
| `occurredAt` | todos | Opcional. Si falta, se usa la hora de recepción. |

Respuestas:

- `200 { "accepted": true, "duplicate": false }` — guardado.
- `200 { "accepted": true, "duplicate": true }` — ya se había recibido; no se procesa de nuevo.
- `400 { "accepted": false, "error": "..." }` — falta un campo o el tipo no existe.

## Idempotencia

La clave del inbox es `station:eventId`. Reenviar el mismo evento no crea nada.
Si el PLC real no puede dar un consecutivo (M3), la clave tendrá que armarse con código, estación
y una ventana de tiempo, que es más frágil.

## Qué hace STR con cada evento

| Evento | Regla |
|---|---|
| `LotCodeRead` | Valida el lote. Si es válido, registra el bin y activa el lote. Si no, deja el bin en revisión. |
| `InboundBinWeighed` | Asigna el peso a la lectura más antigua sin peso de esa estación. |
| `OutboundBinWeighed` | Registra el bin y lo liga con el pack más antiguo sin bin de esa salida. |
