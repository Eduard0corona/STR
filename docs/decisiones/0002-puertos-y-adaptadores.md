# 0002. Integraciones detrás de puertos

**Estado:** aceptada (23 de noviembre de 2026)

## Contexto
El protocolo del PLC, el formato del ERP y varios detalles del Sizer aún no están definidos, y dependen de terceros.

## Decisión
El núcleo solo conoce interfaces (`ISizerGateway`, `IErpPublisher`, `IInbox`, `IOutbox`...).
Cada sistema externo tiene su proyecto de integración, que traduce su formato al modelo de STR.

## Consecuencias
- Cambiar de protocolo, de versión del Sizer o de ERP solo toca su adaptador.
- Se puede desarrollar y probar con simuladores.
- Hay un adaptador de ERP por destino; agregar Oracle no afecta a SAP.
