# Integración con el PLC Rochin

**Estado: provisional.** El mecatrónico confirmó el 11 de diciembre que el PLC le manda requests a una API REST de
STR (Modbus TCP como segunda opción), cada uno con un id único; que detiene el bin hasta que STR valida, con 5 s para
responder; y que en la salida solo manda el código del bin. Los campos de este contrato siguen siendo provisionales y
quedan preguntas abiertas (M1 a M12 en [preguntas-abiertas.md](../preguntas-abiertas.md)).
La propuesta de estados de la recepción para revisar con el mecatrónico está en [plc-estados.md](plc-estados.md).
Cuando se defina el protocolo real, solo cambia el proyecto `Str.Integrations.Plc`.
La propuesta de contrato definitivo, para validar con el mecatrónico, está en [plc-contrato-v1.md](plc-contrato-v1.md)
(ADR 0019). De ella ya están la lectura con su decisión, su estado, el peso con el id de su lectura y el latido
(secciones 1, 2, 3 y 6), y con las respuestas del 19 de diciembre, la decisión del operador con el botón del panel
(ADR 0023) y el bin de salida con su salida (M6); el modo sin STR no lleva endpoint. El simulador del dashboard ya manda todo con el
v1; el contrato de abajo sigue en STR, pero el simulador ya no lo usa.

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
| `eventId` | todos | Obligatorio. Consecutivo o id único del PLC, de a lo más 149 caracteres. |
| `type` | todos | `LotCodeRead`, `InboundBinWeighed` u `OutboundBinWeighed`. |
| `station` | todos | Obligatorio. Estación que generó el evento, de a lo más 50 caracteres. |
| `lotCode` | `LotCodeRead` | Obligatorio. Código leído en recepción, de a lo más 100 caracteres; si llega vacío, el bin queda en revisión. |
| `weightKg` | los dos pesajes | Peso neto en kilogramos. Obligatorio en `InboundBinWeighed`. En `OutboundBinWeighed` es opcional: sin él, el bin se liga pero no se envía al ERP. Va de -999999999.999 a 999999999.999, lo que cabe en su columna. |
| `binCode` | `OutboundBinWeighed` | Obligatorio. Código único del bin de salida, de a lo más 100 caracteres. |
| `outletId` | `OutboundBinWeighed` | Obligatorio. Salida del Sizer que llenó el bin. **Ya no se sostiene:** el PLC solo mandará el código del bin (11 de diciembre); falta cómo saber la salida (M6). |
| `occurredAt` | todos | Opcional. Si falta, se usa la hora de recepción. |

Ninguno de los campos de texto puede llevar caracteres de control. Lo que la base no puede guardar se rechaza
con `400` al entrar: en el inbox fallaría en cada intento y detendría la cola unos 20 s.

Respuestas:

- `200 { "accepted": true, "duplicate": false }` — guardado.
- `200 { "accepted": true, "duplicate": true }` — ya se había recibido; no se procesa de nuevo.
- `400 { "accepted": false, "error": "..." }` — falta un campo, el tipo no existe o el JSON no es válido.
- `413` — el cuerpo pasa de 64 KB (todo `/integrations`, ADR 0025). STR no guardó nada y lo anota en su log y en los
  rechazos de la vista Técnico.

## Idempotencia

La clave del inbox es `station:eventId`. Reenviar el mismo evento no crea nada.
El PLC manda un id único en cada request (11 de diciembre): un consecutivo entero, único para todo el PLC, que no se
reinicia (19 de diciembre, M3). Así la clave `station:eventId` no se repite.

## Qué hace STR con cada evento

| Evento | Regla |
|---|---|
| `LotCodeRead` | Valida el lote. Si es válido, registra el bin y activa el lote. Si no, deja el bin en revisión. |
| `InboundBinWeighed` | Asigna el peso a la lectura validada o liberada más antigua sin peso de esa estación, y se salta las que están en revisión. Si no hay ninguna, el peso queda en «Pesos sin lectura», en la vista Técnico. Ver el defecto conocido en el README («Pendientes»); con el contrato v1 el peso trae el id de su lectura y no tiene ese defecto. |
| `OutboundBinWeighed` | Registra el bin y lo liga con el pack más antiguo sin bin de esa salida. Si trae peso, encola el envío al ERP. |
