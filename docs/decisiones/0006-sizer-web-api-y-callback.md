# 0006. Sizer por Web API en JSON y eventos por callback

**Estado:** aceptada (24 de noviembre de 2026)

## Contexto
El Sizer es versión 14. Ofrece SOAP/WCF y, desde esa versión, Web API en JSON. El callback SOAP no funciona
en .NET moderno sobre Linux. La API atiende una petición a la vez y bloquea la pantalla del operador.

## Decisión
- Usar la Web API en JSON.
- Recibir eventos por callback: el Sizer hace POST a una URL de STR, que guarda y responde.
- Usar `GetEvents` para recuperar lo perdido tras una caída. Long polling queda como alternativa.
- Suscribirse con nombres exactos de evento, sin comodines.

## Consecuencias
- STR no consulta al Sizer en ciclos.
- El Sizer debe alcanzar por red al servidor de STR.
- Las banderas que escriben en el Sizer vienen apagadas por defecto.
