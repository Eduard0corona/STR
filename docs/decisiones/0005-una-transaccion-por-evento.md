# 0005. Una transacción por evento y avisos después del commit

**Estado:** aceptada (25 de noviembre de 2026)

## Contexto
Un evento puede cambiar varias cosas: crear un bin, ligarlo a un pack y encolar un envío.
Si falla a la mitad, un reintento no debe encontrar restos.

## Decisión
`TraceabilityService` no guarda. El worker del inbox o el endpoint confirman todo junto:
el cambio de dominio, el marcado del mensaje y el outbox. Los avisos a SignalR se acumulan y se envían tras el commit.

## Consecuencias
- Cada evento se aplica completo o no se aplica.
- El dashboard nunca ve un cambio que no quedó guardado.
- Las llamadas al Sizer dentro de una transacción deben poder repetirse; por eso se busca el lote por nombre antes de crearlo.
