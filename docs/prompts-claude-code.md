# Primer prompt para Claude Code

Pega lo siguiente en Claude Code, dentro del repositorio.

---

Lee `CLAUDE.md` y `README.md` antes de empezar. Este repositorio es el esqueleto de STR, un sistema de trazabilidad.
El backend .NET se escribió sin poder compilarlo, así que tu primera tarea es dejarlo funcionando sin cambiar el diseño.

Haz esto en orden y detente al terminar cada paso para decirme qué encontraste:

**Paso 1. Compilar.**
Corre `dotnet build Str.slnx` y corrige los errores. Reglas:
- Corrige lo mínimo necesario. No reorganices proyectos ni cambies la arquitectura.
- Si el SDK instalado no es .NET 10, dime cuál hay y propón el cambio en `Directory.Build.props`
  y `Directory.Packages.props` antes de hacerlo.
- Si un error revela un problema de diseño y no solo de sintaxis o tipos, no lo parches: explícamelo.
- Al final dime cuántos errores hubo y de qué tipo.

**Paso 2. Arrancar y recorrer el flujo.**
Levanta PostgreSQL con `docker compose up -d` y la API con `dotnet run --project src/Str.Api`.
Recorre el flujo simulado completo con peticiones HTTP, igual que lo hace el panel del dashboard:
1. `POST /api/lots` con un lote.
2. `POST /integrations/plc/events` con `LotCodeRead`.
3. `POST /integrations/plc/events` con `InboundBinWeighed`.
4. `POST /api/sim/pack-complete`.
5. `POST /integrations/plc/events` con `OutboundBinWeighed`.
6. `GET /api/overview`.

El resultado esperado es un bin de salida ligado a su pack y un mensaje en el outbox marcado como enviado.
Prueba también estos tres casos y dime qué pasó en cada uno:
- Reenviar el mismo evento del PLC: debe responder `duplicate: true` y no crear nada.
- Leer un lote no registrado: el bin debe quedar en `PendingReview`; luego libéralo y recházalo en dos bins distintos.
- Mandar `OutboundBinWeighed` antes que el pack: debe quedar sin pack y ligarse cuando llegue.

No enciendas `Sizer:SubscribeOnStartup` ni `Traceability:ActivateBatchesInSizer`, y no llames al Sizer.

**Paso 3. Pruebas automáticas.**
Agrega un proyecto `tests/Str.Tests` con xUnit que cubra `TraceabilityService` y la idempotencia del inbox,
contra un PostgreSQL real (Testcontainers), porque las reglas dependen de índices únicos y de `ON CONFLICT`.
Casos mínimos:
- Lote válido: valida el bin y activa el lote.
- Lote no registrado y lote cerrado: el bin queda en revisión.
- Liberar y rechazar un bin en revisión; no se puede revisar dos veces.
- El peso de entrada se asigna a la lectura más antigua sin peso.
- `PackComplete` repetido no crea un segundo pack.
- Pack con dos lotes: guarda el desglose por lote.
- Bin de salida antes y después del pack: en ambos órdenes termina ligado y con un solo mensaje en el outbox.
- Evento del PLC repetido: `TryAddAsync` devuelve false.
- `SizerEventParser`: un evento, una lista, un `{ Events: [...] }` y un objeto envoltorio.
- `SizerEventKeys`: clave de `PackComplete` y clave general.

Si una prueba falla por un error real del código, corrige el código y dime cuál era el error.

**Al terminar los tres pasos**, dame un resumen corto: qué quedó verificado, qué corregiste y qué sigue sin verificar.
No hagas commit hasta que te lo pida.

---

# Prompts siguientes, uno por sesión

**Migraciones.** Sustituye `EnsureCreated` por migraciones de EF Core. Crea la migración inicial, aplica migraciones
al arrancar solo en desarrollo, y documenta en el README cómo aplicarlas en planta.

**Documentación.** Crea `docs/` con: `arquitectura.md`, `flujo.md`, `glosario.md`, `preguntas-abiertas.md`
(con las respuestas ya recibidas, textuales), `integraciones/sizer.md`, `integraciones/plc.md`, y `decisiones/`
con un ADR corto por cada decisión listada en `CLAUDE.md`. No copies documentación de TOMRA.

**Simulador de TOMRA.** Con el simulador corriendo en `localhost:8001`: enciende `Sizer:SubscribeOnStartup`,
provoca un evento, revisa `inbox_messages` y dime si el cuerpo del callback se parseó o quedó como `unparsed`.
Ajusta `SizerEventParser` si hace falta. Después prueba `ChangeBatch` con solo el nombre del lote y dime qué responde.
