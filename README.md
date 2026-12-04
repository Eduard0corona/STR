# STR — Sistema de trazabilidad

Backend .NET + PostgreSQL, dashboard React + SignalR. Esta versión simula el flujo completo de la línea.

## Estado

- El frontend se compiló (`npm run build`).
- La solución .NET compila con el SDK de .NET 10 y `dotnet test Str.slnx` pasa completo (requiere Docker).
- Cada pull request pasa por el CI (`.github/workflows/ci.yml`): compilación sin advertencias, pruebas y build del
  frontend. Además lo revisa Claude ([docs/revision-automatica.md](docs/revision-automatica.md)).
- Apunta a `net10.0`. Para otra versión, cambia `TargetFramework` en `Directory.Build.props`
  y las versiones en `Directory.Packages.props`.

## Arranque

```bash
docker compose up -d                             # PostgreSQL
dotnet build Str.slnx
dotnet run --project src/Str.Api                 # http://localhost:5080; aplica las migraciones al arrancar
cd web && npm install && npm run dev             # http://localhost:5173
```

Si tu base local se creó antes de las migraciones (con `EnsureCreated`), la API no arranca
(`42P07: relation "inbox_messages" already exists`). Bórrala una vez con `docker compose down -v`.

## Migraciones

El esquema vive en migraciones de EF Core, en `src/Str.Infrastructure/Persistence/Migrations`. La versión de
`dotnet ef` está fijada en `dotnet-tools.json`; se instala con `dotnet tool restore`.

### En desarrollo

La API aplica las migraciones pendientes al arrancar, solo en `Development`. En una base vacía, EF registra un error
al consultar `__EFMigrationsHistory` antes de crearla; es normal.

Si cambias el modelo (entidades o `StrDbContext`), crea la migración y revisa el archivo que genera:

```bash
dotnet ef migrations add <NombreEnIngles> --project src/Str.Infrastructure --output-dir Persistence/Migrations
```

La prueba `Model_has_no_changes_without_a_migration` falla si el modelo cambió y falta su migración.

Los comandos que se conectan a la base, como `migrations remove` o `database update`, toman la cadena de la variable
`ConnectionStrings__Str`. Con la base de `docker compose`:

```bash
export ConnectionStrings__Str="Host=localhost;Port=5432;Database=str;Username=str;Password=str_dev"
dotnet ef migrations remove --project src/Str.Infrastructure
```

### En planta

Fuera de `Development` la API no cambia el esquema: las migraciones se aplican antes de desplegar cada versión.
Si a la base le falta alguna, la API no arranca y dice cuál. Si al arrancar no puede consultar la base (no responde
o rechaza las credenciales), arranca igual y deja la causa en el log.

1. Respalda la base: `pg_dump -Fc -h <host> -U <usuario> -d str -f str-antes-de-<versión>.dump`.
2. Desde el commit que se va a desplegar, genera el script. Es idempotente: solo aplica lo que falte.
   ```bash
   dotnet tool restore
   dotnet ef migrations script --idempotent --project src/Str.Infrastructure -o migraciones.sql
   ```
3. Revisa `migraciones.sql` y aplícalo en la base de planta. Cada migración va en su propia transacción: si una falla,
   se deshace completa y `psql` se detiene.
   ```bash
   psql -h <host> -U <usuario> -d str -v ON_ERROR_STOP=1 -f migraciones.sql
   ```
4. Comprueba la última migración aplicada:
   `SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1 DESC LIMIT 1;`
5. Despliega la API.

Si en el equipo de planta no hay `psql`, usa un bundle: un ejecutable autocontenido que no necesita .NET instalado.

```bash
dotnet ef migrations bundle --project src/Str.Infrastructure --self-contained -r linux-x64 -o efbundle
./efbundle --connection "Host=<host>;Database=str;Username=<usuario>;Password=<contraseña>"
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

Al terminar, busca el bin de salida o el lote en el panel "Trazabilidad": muestra de qué lotes vino el bin, adónde
fue la fruta del lote y si el envío al ERP salió.

## Usar el simulador de TOMRA en vez del paso 3

Lo que llega del simulador se ve en el panel «Eventos del Sizer» del dashboard: cada evento con su resumen (salida,
lotes, frutas y peso de un `PackComplete`; lote y etapa de un evento de lote), su JSON y qué hizo STR con él. Un
`PackComplete` de una salida que no está en `Traceability:BinOutletIds` sale como ignorado, y un cuerpo que STR no
reconoce sale como «formato no reconocido».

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
- `GET /api/trace/outbound-bin?code=`, `GET /api/trace/lot?code=` — trazabilidad de un bin de salida o de un lote.
- `GET /api/sizer-events?type=&limit=` — los últimos eventos del Sizer tal como llegaron, con lo que STR hizo con cada
  uno. Lee el inbox; no llama al Sizer.
- `GET /api/sizer/staged-batches`, `GET /api/sizer/outlets` — diagnóstico del Sizer, uso manual.
- `POST /api/sim/pack-complete` — solo en desarrollo.
- `/hubs/monitor` — SignalR. `GET /health`.

## Documentación

Está en [`docs/`](docs/README.md): arquitectura, flujo, glosario, decisiones y preguntas abiertas con la planta.

## Pendientes

1. Clave de los eventos de lote del Sizer: `GetEvents` devuelve `EventTime` sin fracción de segundo y el callback con
   7 decimales, así que la clave `{EventName}:{Id}:{EventTime}` cambia según la vía. Cuando STR vuelve de una caída,
   el Sizer le reenvía los callbacks pendientes (se vio con `PackComplete`) y la recuperación los vuelve a pedir, así
   que cada `BatchChange` ocurrido durante la caída se procesaría dos veces. Con `ActivateBatchesInSizer` apagada no tiene efecto; encendida,
   un `BatchChange` repetido cierra los demás lotes activos. `PackComplete` no se afecta. Visto en la prueba del
   simulador (`docs/pruebas/2026-12-03-simulador-sizer/`).
2. Llamadas seguidas al Sizer: al arrancar y cada 10 minutos, STR manda `Subscribe`, `GetLastEventId` y, si hace
   falta, `GetEvents` por cada uno de los 4 eventos, en menos de un segundo; al apagar, 4 `UnSubscribe` seguidos.
   Rompe la regla de no bajar de 5 segundos entre llamadas. Visto en la prueba del simulador.
3. Adaptador real del PLC y adaptadores de ERP (SAP/Oracle).
4. Usuarios, roles y auditoría. Peso manual del bin de salida.
5. Peso de entrada con su bin en revisión: el peso va a la lectura validada más antigua sin peso, no a la suya.
   Si ya se leyó otro bin válido, cae en ese; si no, se descarta. Los pesos que siguen pueden caer en el bin
   equivocado o perderse. Se resuelve cuando el mecatrónico diga si el PLC espera la validación de STR.
6. Evento abandonado cuando el Sizer falla o no responde: con `Traceability:ActivateBatchesInSizer` encendida, un
   evento que activa un lote se abandona tras 10 intentos (unos 3 min si el Sizer no contesta) y el peso de ese bin
   puede caer en otro. Además, cada reintento vuelve a llamar al Sizer a los 2 s, por debajo de los 5 s que permite
   su API. Aparece en el dashboard, pero no se puede reprocesar. Hay que resolverlo antes de encender la bandera; se
   decide cuando el encargado diga quién crea los lotes en el Sizer y qué pasa con la línea si STR cae.
7. Recuperación de eventos del Sizer: si el Sizer reinicia su numeración mientras STR está caído y la numeración nueva
   alcanza o rebasa el último id que STR recibió, STR no ve los eventos de la numeración nueva hasta ese id. Detectarlo
   depende de saber si `GetEvents` incluye sus extremos (T2): la prueba del simulador indica que sí, pero falta
   confirmarlo con una llamada directa. Detalle en `docs/integraciones/sizer.md`.
8. Liberar un bin de un lote cerrado lo reabre y, con `Traceability:ActivateBatchesInSizer` encendida, lo vuelve a
   activar en el Sizer con `ChangeBatch`, que cambia de lote en toda la máquina: el lote que corría queda cerrado y su
   fruta se atribuye al viejo. Hay que decidir qué debe pasar antes de encender la bandera (preguntas E2 y E8).
