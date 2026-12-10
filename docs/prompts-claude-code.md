# Primer prompt para Claude Code

**Estado:** hecho en el PR #2 (30 de noviembre de 2026).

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
Ya existe `tests/Str.Tests` (xUnit), escrito también sin compilar. Usa PostgreSQL real con Testcontainers,
así que necesita Docker corriendo. Corre `dotnet test Str.slnx` y deja todas las pruebas en verde. Reglas:
- Si una prueba no compila, corrige la prueba.
- Si una prueba falla, decide con cuidado quién está mal. Si es el código, corrígelo y dime cuál era el error.
  Si es la prueba, corrígela y dime por qué estaba mal. No borres ni debilites una prueba para que pase.
- Si las versiones de paquetes de prueba no resuelven, ajústalas en `Directory.Packages.props`.
- Agrega las pruebas que veas que faltan para `InboxProcessor` y `OutboxDispatcher` (reintentos, `SKIP LOCKED`,
  avisos después del commit).

**Al terminar los tres pasos**, dame un resumen corto: qué quedó verificado, qué corregiste y qué sigue sin verificar.
No hagas commit hasta que te lo pida.

---

# Prompts siguientes, uno por sesión

**Migraciones.** *Hecho en el PR #4.* Sustituye `EnsureCreated` por migraciones de EF Core. Crea la migración inicial, aplica migraciones
al arrancar solo en desarrollo, y documenta en el README cómo aplicarlas en planta.

**Documentación.** *Hecho en diciembre de 2026.* `docs/` ya existe. Revísala contra el código ya compilado y corrige lo que haya quedado
desfasado. Agrega un ADR por cada decisión nueva. No copies documentación de TOMRA.

**Simulador de TOMRA.** *Hecho el 3 de diciembre de 2026 ([pruebas/2026-12-03-simulador-sizer](pruebas/2026-12-03-simulador-sizer/README.md)).* Con el simulador corriendo en `localhost:8001`: enciende `Sizer:SubscribeOnStartup`,
provoca un evento, revisa `inbox_messages` y dime si el cuerpo del callback se parseó o quedó como `unparsed`.
Ajusta `SizerEventParser` si hace falta. Después prueba `ChangeBatch` con solo el nombre del lote y dime qué responde.
