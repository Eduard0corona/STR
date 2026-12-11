# Integración con el PLC Rochin

**Estado: provisional.** El protocolo real no está definido (preguntas M1 a M12 en
[preguntas-abiertas.md](../preguntas-abiertas.md)). Para simular el flujo se usa HTTP con JSON.
La propuesta de estados de la recepción para revisar con el mecatrónico está en [plc-estados.md](plc-estados.md).
Cuando se defina el protocolo real, solo cambia el proyecto `Str.Integrations.Plc`.
La propuesta de contrato definitivo, para validar con el mecatrónico, está en [plc-contrato-v1.md](plc-contrato-v1.md)
(ADR 0019). Mientras no se construya, el simulador y las pruebas usan el contrato de abajo.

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
| `lotCode` | `LotCodeRead` | Obligatorio. Código leído en recepción; si llega vacío, el bin queda en revisión. |
| `weightKg` | los dos pesajes | Peso neto en kilogramos. Obligatorio en `InboundBinWeighed`. En `OutboundBinWeighed` es opcional: sin él, el bin se liga pero no se envía al ERP. |
| `binCode` | `OutboundBinWeighed` | Obligatorio. Código único del bin de salida. |
| `outletId` | `OutboundBinWeighed` | Obligatorio. Salida del Sizer que llenó el bin. **Supuesto por confirmar (M6).** |
| `occurredAt` | todos | Opcional. Si falta, se usa la hora de recepción. |

Respuestas:

- `200 { "accepted": true, "duplicate": false }` — guardado.
- `200 { "accepted": true, "duplicate": true }` — ya se había recibido; no se procesa de nuevo.
- `400 { "accepted": false, "error": "..." }` — falta un campo, el tipo no existe o el JSON no es válido.

## Idempotencia

La clave del inbox es `station:eventId`. Reenviar el mismo evento no crea nada.
Si el PLC real no puede dar un consecutivo (M3), la clave tendrá que armarse con código, estación
y una ventana de tiempo, que es más frágil.

## Qué hace STR con cada evento

| Evento | Regla |
|---|---|
| `LotCodeRead` | Valida el lote. Si es válido, registra el bin y activa el lote. Si no, deja el bin en revisión. |
| `InboundBinWeighed` | Asigna el peso a la lectura validada o liberada más antigua sin peso de esa estación, y se salta las que están en revisión. Si no hay ninguna, el peso se pierde: solo se avisa a quien tenga el dashboard abierto, y no queda en `/api/overview` ni en el log, sino solo como evento crudo en `inbox_messages`. Ver el defecto conocido en el README («Pendientes»). |
| `OutboundBinWeighed` | Registra el bin y lo liga con el pack más antiguo sin bin de esa salida. Si trae peso, encola el envío al ERP. |
