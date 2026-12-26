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
5. Despliega la API ([docs/despliegue.md](docs/despliegue.md)).

Si en el equipo de planta no hay `psql`, usa un bundle: un ejecutable autocontenido que no necesita .NET instalado.

```bash
dotnet ef migrations bundle --project src/Str.Infrastructure --self-contained -r linux-x64 -o efbundle
./efbundle --connection "Host=<host>;Database=str;Username=<usuario>;Password=<contraseña>"
```

## Simular el flujo

Abre `http://localhost:5173` y entra a la vista «Simulador», con un usuario de Soporte o Admin. Solo aparece con
`Simulator:Enabled` encendido, como en desarrollo (`launchSettings.json`); en planta viene apagado (ADR 0026). El panel
«Simulador de la línea» tiene los pasos en orden:

| Paso | Quién | Qué manda | Qué hace STR |
|---|---|---|---|
| 0 | Operador | Registra el lote esperado | Lo guarda como pendiente. |
| 1 | PLC | Lectura del código de lote, por el contrato v1 | Contesta `valid` o `review` en el mismo request. Si es válido, activa el lote; si no, deja el bin en revisión. |
| 2 | PLC | Peso neto del bin de entrada, con el id de su lectura | Lo deja en el bin de esa lectura, esté como esté. Si la lectura no ha llegado o ya tenía peso, queda en «Pesos sin lectura», en la vista Técnico; en el primer caso se liga cuando llega. |
| 3 | Sizer | `PackComplete` de una salida | Registra el pack con su desglose por lote. |
| 4 | PLC | Código, salida y peso del bin de salida | Liga bin con pack de esa salida y encola el envío al ERP. |

Todos los pasos del PLC mandan lo mismo que mandará el PLC con el [contrato v1](docs/integraciones/plc-contrato-v1.md),
pero por `/api/sim/plc/v1/…`, con la sesión y anotados en la bitácora; el servidor pone las estaciones `simulador` y
`simulador-salida`. Una lectura en revisión se decide con «Continuar» o «Rechazar»
(paso 1b), como el botón del panel de Rochin (ADR 0023).

Casos que conviene probar:

- **Lote inválido:** lee un código que no registraste. STR contesta `review`, y el bin queda "En revisión" en la
  vista Operación. Decide con «Continuar» o «Rechazar» (paso 1b), como el botón del panel; «Consultar estado» dice lo
  que el PLC vería: en revisión, y luego liberada o rechazada. STR revisa el lote cuando llega la decisión, no cuando
  llegó la lectura: si el lote sigue sin registrarse, «Continuar» deja el bin rechazado y STR avisa que hay que sacarlo
  de la línea (ADR 0023). Si lo registras en el paso 0 antes de presionar «Continuar», el bin se libera en ese lote, y
  el motivo de la tarjeta («Lote no registrado») ya no se cumple.
- **Idempotencia:** usa "Reenviar el último request del PLC". Una lectura reenviada contesta lo mismo; un peso o un bin
  de salida reenviado se descarta como duplicado. Ninguno crea nada.
- **Orden invertido:** manda el paso 4 antes que el 3. El bin queda "esperando pack" y se liga cuando llega el pack.
- **Caída del ERP:** no aplica aún con el adaptador de log; el outbox ya reintenta con espera creciente.

El paso 3 fabrica un `PackComplete` con la forma documentada del Sizer. Solo existe en desarrollo.

Al terminar, busca el bin de salida o el lote en la vista «Trazabilidad», o toca su código en «Operación»: muestra de
qué lotes vino el bin, adónde fue la fruta del lote y si el envío al ERP salió.

## Usar el simulador de TOMRA en vez del paso 3

Lo que llega del simulador se ve en el panel «Eventos del Sizer», en la vista «Técnico» del dashboard: cada evento con su resumen (salida,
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
| `Traceability:BinOutletIds` | `[1, 2, 3]` | Salidas que llenan bins. Viene vacía, y vacía cuentan todas. |
| `Sizer:MinSecondsBetweenCalls` | `5` | Pausa mínima entre llamadas al Sizer. Se puede alargar; con menos de 5, STR no arranca. |

`Sizer:SubscribeOnStartup` y `Traceability:ActivateBatchesInSizer` escriben en el Sizer. Vienen apagadas: enciéndelas
solo contra el simulador.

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
| Cierre de lote | Al llegar `BatchChange` de un lote, se cierran los activos que se activaron antes que él | `OnBatchChangedAsync` |
| Operador | Usuarios y roles propios de STR (ADR 0022): quien registra un lote sale de la sesión. Un bin en revisión se decide en el panel de Rochin, y quien decidió es el `operator` del PLC o «panel del PLC» (ADR 0023) | `Endpoints.MapOperator`, `ReceptionDecision` |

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
| `Str.Integrations.Plc` | Contratos del PLC: el provisional y la recepción y el latido del v1. |
| `Str.Integrations.Erp` | Adaptador de desarrollo que escribe al log. |
| `Str.Api` | Endpoints, hub de SignalR y workers. |
| `web` | Dashboard en cuatro vistas: Operación, Trazabilidad, Técnico y Simulador. |

## Endpoints

- `POST /integrations/plc/events`, `POST /integrations/sizer/events/{clave}` — entradas de equipos; guardan en inbox.
  La clave del Sizer es el último tramo de `Sizer:CallbackUrl` (ADR 0025); sin clave configurada, la ruta es
  `/integrations/sizer/events`. Todo `/integrations` rechaza cuerpos de más de 64 KB con `413`.
- `GET /api/admin/devices`, `POST /api/admin/devices`, `POST /api/admin/devices/{id}/revoke`,
  `POST /api/admin/devices/{id}/register-this` — administrador: las pantallas de la planta (ADR 0024).
- `GET /api/health` — el nombre y el color de cada componente, sin su mensaje ni configuración: supervisor, Soporte, Admin y pantallas de salud.
- `POST /api/lots` — supervisor: registra un lote y contesta `created` (si es nuevo), `code` y `status` (un lote cerrado no cambia: sus bins siguen en revisión). Dos registros simultáneos del mismo lote nuevo contestan los dos `200`, uno con `created: true`. Los bins en revisión se deciden en el panel de Rochin (ADR 0023).
- `GET /api/overview` — estado para el dashboard: lo reciente, los lotes activos, los bins en revisión (del más viejo
  al más nuevo, hasta 100, con el total) y el estado del envío al ERP de cada bin de salida.
- `GET /api/trace/outbound-bin?code=`, `GET /api/trace/lot?code=` — trazabilidad de un bin de salida o de un lote.
- `GET /api/sizer-events?type=&limit=` — los últimos eventos del Sizer tal como llegaron, con lo que STR hizo con cada
  uno. Lee el inbox; no llama al Sizer.
- `GET /api/status` — salud de cada componente, huecos en que STR no estuvo corriendo y configuración sin secretos.
  Lee la base de STR y lo que STR registró de sus llamadas; no llama al Sizer (ADR 0016).
- `GET /api/sizer/staged-batches`, `GET /api/sizer/outlets` — diagnóstico del Sizer, uso manual.
- `POST /api/sim/lots` — el paso 0 del Simulador: registra el lote esperado, como `POST /api/lots`, para Soporte o Admin.
- `POST /api/sim/plc/v1/reception/reads`, `GET …/reception/reads/{requestId}`, `POST …/reception/weights`,
  `…/reception/decisions` y `…/outbound-bins` — el Simulador: Soporte o Admin, solo con `Simulator:Enabled`.
- `POST /api/sim/pack-complete` — solo en desarrollo, y con `Simulator:Enabled`.
- `/hubs/monitor` — SignalR. `GET /health`.

## Documentación

Está en [`docs/`](docs/README.md): arquitectura, flujo, glosario, decisiones y preguntas abiertas con la planta.

## Pendientes

1. Adaptador real del PLC y adaptadores de ERP (SAP/Oracle).
2. Usuarios, roles y auditoría. Peso manual del bin de salida.
3. Peso de entrada con su bin en revisión, con el contrato provisional: el peso va a la lectura validada más antigua
   sin peso, no a la suya. Si ya se leyó otro bin válido, cae en ese; si no, queda en «Pesos sin lectura». Los pesos
   que siguen pueden caer en el bin equivocado. El contrato v1 (ADR 0019) lo corrige: el peso trae el id de su lectura.
   El mecatrónico acordó que el PLC puede mandarlo (19 de diciembre); falta construirlo en el PLC.
4. Evento abandonado cuando el Sizer falla o no responde: con `Traceability:ActivateBatchesInSizer` encendida, un
   evento que activa un lote se abandona tras 10 intentos (unos 3 min si el Sizer no contesta) y el peso de ese bin
   puede caer en otro. Los reintentos ya respetan los 5 s entre llamadas al Sizer (`SizerCallGate`, ADR 0014), pero
   siguen siendo llamadas en ciclo y el evento se sigue abandonando. Aparece en el dashboard, pero no se puede reprocesar. Hay que resolverlo antes de
   encender la bandera; se decide cuando el encargado diga quién crea los lotes en el Sizer y qué pasa con la línea si
   STR cae.
5. Recuperación de eventos del Sizer: si el Sizer reinicia su numeración mientras STR está caído y la numeración nueva
   alcanza o rebasa el cursor de la recuperación, STR no ve los eventos de la numeración nueva hasta ese id. Detectarlo
   depende de saber si `GetEvents` incluye sus extremos (T2): la prueba del simulador indica que sí, pero falta
   confirmarlo con una llamada directa. Detalle en `docs/integraciones/sizer.md`.
6. Liberar un bin de un lote cerrado lo reabre y, con `Traceability:ActivateBatchesInSizer` encendida, lo vuelve a
   activar en el Sizer con `ChangeBatch`, que cambia de lote en toda la máquina: el lote que corría queda cerrado y su
   fruta se atribuye al viejo. Hay que decidir qué debe pasar antes de encender la bandera (preguntas E2, E8 y E15).
7. Quitar el panel «Simulador de la línea» antes de salir a producción. En planta lo que manda se liga con los packs,
   bins y pesos reales, así que no se usa en cuanto pase fruta. Los lotes ya se registran en Operación, con el rol
   Supervisor; si el ERP da los lotes (E17), eso puede cambiar. Detalle en `docs/despliegue.md`, «Pendiente».
