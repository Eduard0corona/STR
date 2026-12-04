# 0003. Inbox con clave única

**Estado:** aceptada (23 de noviembre de 2026)

## Contexto
El PLC y el Sizer pueden reenviar un mismo evento por reintentos o reconexiones. Un duplicado crearía bins o pesos de más.

## Decisión
Todo mensaje entrante se guarda primero en `inbox_messages` con una clave única por origen, usando
`ON CONFLICT DO NOTHING`. Un worker lo procesa después.

Claves: `station:eventId` para el PLC; `PackComplete:{BatchGuid}:{PackId}` y `{EventName}:{Id}:{EventTime}` para el Sizer.
La de los eventos de lote cambió a `{EventName}:{Id}:{BatchGuid}`, más `:{Stage}` en `BatchStageChanged` ([ADR 0014](0014-llamadas-y-claves-del-sizer.md)).

## Consecuencias
- El endpoint responde de inmediato, como exige el callback del Sizer.
- Un evento repetido se descarta al entrar, sin lógica adicional en las reglas.
- Queda un registro crudo de todo lo recibido, útil para auditar y reprocesar.
- La calidad de la clave depende de lo que mande cada equipo.
