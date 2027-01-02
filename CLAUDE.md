# STR — Sistema de trazabilidad

Sistema de trazabilidad para una línea de empaque de fruta. Recibe eventos del PLC Rochin y del Sizer
(TOMRA Compac, versión 14), liga cada bin con su lote y envía el resultado al ERP.
Entrega de la etapa 1: 15 de marzo de 2027.

## Stack

- Backend: .NET (`net10.0`), ASP.NET Core minimal API, EF Core, PostgreSQL. Se despliega en Linux, en planta.
- Tiempo real: SignalR.
- Frontend: React + TypeScript + Vite + Tailwind CSS 4, en `web/`. Sin el reset de Tailwind y solo con los colores
  propios (`web/src/tailwind.css`), que salen de los temas (`web/src/themes.css`); los estilos propios siguen en
  `web/src/app.css`. Ningún color va fijo en un componente: no cambiaría con el tema.
- Paquetes con versión central en `Directory.Packages.props`. Solución en formato `.slnx`.

## Comandos

```bash
docker compose up -d                     # PostgreSQL
dotnet tool restore                      # dotnet-ef, para las migraciones
dotnet build Str.slnx
dotnet test Str.slnx                     # necesita Docker (Testcontainers)
dotnet run --project src/Str.Api         # http://localhost:5080
cd web && npm install && npm run dev     # http://localhost:5173
cd web && npm run build                  # typecheck + build del frontend
deploy/publish.sh                        # arma lo que se copia a planta (docs/despliegue.md)
sudo deploy/update.sh                    # en planta, desde el paquete: actualiza (despliegue.md, sección 4)
sudo deploy/certificados.sh servidor <ip> # en planta: certificado HTTPS de la autoridad propia (ADR 0021)
sudo /opt/str/deploy/admin.sh crear <usuario> # en planta: el primer administrador (ADR 0022)
```

El esquema está en migraciones de EF Core (`src/Str.Infrastructure/Persistence/Migrations`). En desarrollo la API
las aplica al arrancar; en planta se aplican antes de desplegar (sección «Migraciones» del README), y si falta alguna,
la API no arranca. Si cambia el modelo:
`dotnet ef migrations add <Nombre> --project src/Str.Infrastructure --output-dir Persistence/Migrations`.

## Estructura

| Proyecto | Responsabilidad | Depende de |
|---|---|---|
| `Str.Domain` | Entidades y estados: `Lot`, `InboundBin`, `Pack`, `PackLot`, `OutboundBin` | nada |
| `Str.Application` | `TraceabilityService` (reglas) y puertos (`IInbox`, `IOutbox`, `ISizerGateway`, `IErpPublisher`, `IRealtimeNotifier`, `IStrDbContext`) | Domain |
| `Str.Infrastructure` | EF Core, tablas de inbox y outbox, `InboxProcessor`, `OutboxDispatcher` | Application |
| `Str.Integrations.Sizer` | Cliente de la Web API del Sizer, parseo de eventos, claves de idempotencia | Application |
| `Str.Integrations.Plc` | Contratos del PLC por HTTP: el provisional y lo construido del v1 | Application |
| `Str.Integrations.Erp` | Adaptadores de ERP; hoy solo uno que escribe al log | Application |
| `Str.Api` | Endpoints, hub de SignalR, workers, composición | todos |
| `web` | Dashboard y simulador de la línea | API |

Las dependencias apuntan hacia adentro. El dominio y la aplicación no conocen PLC, Sizer ni ERP.

## Flujo de un evento

1. Un endpoint de `/integrations/...` recibe el mensaje y lo guarda en el inbox con su clave única. Responde de inmediato.
2. `InboxProcessor` toma un mensaje (`FOR UPDATE SKIP LOCKED`), llama al `IInboxHandler` de su origen
   y marca el mensaje como procesado. Todo en una sola transacción.
3. El handler traduce el mensaje y llama a `TraceabilityService`, que cambia el dominio y, si corresponde, encola en el outbox.
4. Tras confirmar, se envían los avisos a SignalR (`IRealtimeNotifier.FlushAsync`).
5. `OutboxDispatcher` entrega al ERP con reintentos.

## Reglas de diseño que no se rompen

- **Nada se procesa dos veces.** Toda entrada pasa por el inbox con clave única. Toda salida lleva clave de idempotencia.
  Los índices `UNIQUE` de PostgreSQL son la última defensa: no quitarlos.
- **Una transacción por evento.** `TraceabilityService` no llama a `SaveChanges`; lo hace quien lo invoca.
- **Los avisos a SignalR salen después del commit**, nunca antes.
- **Las integraciones viven detrás de puertos.** Si cambia un protocolo o un formato, solo cambia su proyecto de integración.
- **Nada de la planta va fijo en el código.** Salidas, lotes y reglas son configuración o datos.
- **Antes de agregar un registro, pregunta si puede duplicarse** y de dónde sale su clave única.
- Código e identificadores en inglés. Comentarios, documentación y textos de interfaz en español.
- Los comentarios explican el porqué, no el qué.

## Reglas de revisión

La revisión automática de los PR (`docs/revision-automatica.md`) marca como BLOCKER, y deja su check en rojo:

- Un evento procesado dos veces o perdido: una entrada que no pasa por el inbox con clave única, una salida sin clave
  de idempotencia, o un índice `UNIQUE` quitado o debilitado.
- Trazabilidad incorrecta: un bin, un peso o un pack ligado al lote o al bin equivocado, o historial borrado.
- Más de una transacción por evento, o `SaveChanges` dentro de `TraceabilityService`.
- Avisos a SignalR antes del commit.
- El dominio o la aplicación dependiendo de PLC, Sizer o ERP.
- Un uso prohibido del Sizer: consultas en ciclo o por debajo de 5 segundos, llamadas desde el callback,
  suscripciones con comodines, métodos fuera de la lista, o las banderas que escriben en el Sizer encendidas
  en la configuración del repositorio.
- Documentación de TOMRA copiada al repositorio.
- Secretos en el código, la configuración o los logs.
- Pruebas borradas o debilitadas para que pasen.

## API del Sizer: restricciones

- Web API en JSON: `http://<ip>:8001/<Servicio>/api/<Método>`. Sin autenticación ni cifrado; solo red local.
- **Atiende una petición a la vez y bloquea la pantalla del operador.** No consultar en ciclos; nada por debajo de 5 segundos.
  Usar eventos y caché. Toda llamada pasa por `SizerCallGate`: una a la vez y al menos 5 s entre una y otra (ADR 0014).
- El callback debe responder de inmediato y no puede llamar al Sizer mientras responde.
- Suscribirse con nombres exactos de evento, **sin comodines**: con comodines cambia la numeración de ids.
- `PackId` y los ids de evento pueden reiniciarse. Claves: `PackComplete:{BatchGuid}:{PackId}`, y para los eventos de lote
  `{EventName}:{Id}:{BatchGuid}`, más `:{Stage}` en `BatchStageChanged`. La hora no sirve: `GetEvents` devuelve
  `EventTime` sin fracción y el callback con 7 decimales. Falta ver un evento de lote por `GetEvents` (ADR 0014).
- Un pack puede traer fruta de varios lotes, y puede haber varios lotes activos a la vez.
- Valores que significan "nada": `EndTime` en el año 0001, `LastDeliveredBatchId` = -1, GUID en ceros.
- Las etapas de `GetStagedBatches` vienen anidadas en `Children`.
- STR solo usa: `Subscribe`, `UnSubscribe`, `GetLastEventId`, `GetEvents`, `GetNewEvents`, `AddBatch`, `ChangeBatch`,
  `StartNextBatchInQueue`, `FinishBatch`, `GetStagedBatches`, `GetQueuedBatches`, `GetCurrentBatches`, `GetBatch`,
  `GetOutlets` y catálogos de lectura. **No usar** métodos de layouts, productos, control de salidas ni muestreo.
- Las banderas que escriben en el Sizer (`Sizer:SubscribeOnStartup`, `Traceability:ActivateBatchesInSizer`)
  vienen apagadas. No encenderlas ni llamar métodos que modifiquen el Sizer sin que el usuario lo pida.
- La documentación de TOMRA es confidencial. No copiarla al repositorio; solo nuestros resúmenes.

## Supuestos provisionales

La planta real se configura al final. Mientras tanto se simula el flujo con estos supuestos,
marcados en el código como `PROVISIONAL` o `PENDIENTE`. No tratarlos como definitivos.

| Tema | Supuesto |
|---|---|
| Protocolo del PLC | API REST de STR a la que el PLC manda sus requests (confirmado el 11 de diciembre); los campos de `POST /integrations/plc/events` siguen provisionales |
| Consecutivo del PLC | Cada request trae un consecutivo entero, único para todo el PLC y que no se reinicia (confirmado el 19 de diciembre); clave `station:eventId` |
| Validación de lote | Contra los lotes registrados en STR |
| Código de lote en el Sizer | Campo `Name` del lote |
| Bin de entrada | Una lectura = un bin. Contrato provisional: el peso va a la lectura más antigua sin peso; v1: a su lectura |
| Bin de salida | Se liga con el pack más antiguo sin bin de la salida que manda el PLC. El PLC mandará el bin y la salida (19 de diciembre); falta saber si la salida usa la numeración del Sizer (M6) |
| Cierre de lote | Al llegar `BatchChange` de un lote se cierran los activos que se activaron antes que él |
| Salidas que llenan bins | `Traceability:BinOutletIds` |

## Preguntas abiertas con la planta

No resolverlas por cuenta propia. Si una tarea depende de alguna, detente y pregunta.

- **Mecatrónico (PLC):** modelo de Allen-Bradley y si el SCADA corre en la PC de STR; qué espera cuando el lote no es
  válido; si el peso llega siempre después de la validación; si la salida del bin de salida usa la numeración del
  Sizer; el mapa de registros o un PLC de pruebas; que no mande un peso aleatorio si no pudo pesar; la marca de
  «validado a mano» en lo que reenvía del CSV; qué manda con la decisión del botón; el certificado y la clave para
  HTTPS; cómo vuelve a entrar un bin que STR no pudo procesar (`failed`); si el PLC detiene el primer bin de otro lote
  hasta que el operador confirme (M1, M5, M6, M9, M12 a M17).
- **Encargado:** validar contra el lote del Sizer o contra el ERP;
  si se permite el peso manual; si se permite repesar; si los bins se reutilizan con el mismo código;
  quién crea los lotes en el Sizer; en qué campo va el código del ERP; destino y formato del ERP (SAP, Oracle o ambos);
  qué pasa con la línea si STR cae; si un bin de un lote cerrado se rechaza o reabre el lote; si el operador confirma
  el cambio de lote; si el ERP da los lotes con los bins esperados.
- **Cliente:** campos exactos del código de recepción.

Respuestas ya recibidas: el peso llega neto desde automatización; los bins de salida traen código único desde vacíos;
un lote inválido se rechaza a mano o se libera con validación visual y un botón; Pack Printing es de la etapa 2.
Del mecatrónico (11 de diciembre): el PLC le manda requests a una API REST de STR (Modbus TCP como segunda opción),
cada uno con un id único; si STR no responde, guarda en un CSV; detiene el bin hasta que STR valida y le da 5 s; en la
salida solo manda el código del bin, y el `PackComplete` lo recibe STR del Sizer; manda un latido por la API; en una
emergencia la línea podría seguir sin STR. Del 19 de diciembre: el PLC es Allen-Bradley; el id es un consecutivo
entero único para todo el PLC que no se reinicia; el CSV se reenvía solo, con el mismo id y en orden; en la salida
manda el bin y la salida; una lectura fallida llega como «No read»; el latido es por estación, cada 10 s; el modo sin
STR lo decide el supervisor y el PLC lo detecta por el latido; usará HTTPS. Un bin en revisión se libera o se rechaza
con el botón del panel de Rochin (E2, ADR 0023). Textuales en `docs/preguntas-abiertas.md`.

## Estado actual

- El frontend compila. El backend compila con el SDK de .NET 10 y arranca; el flujo simulado se recorrió por HTTP.
- `dotnet test Str.slnx` pasa completo (670 pruebas; las 4 mediciones de carga se saltan sin `STR_MEDIR_CARGA=1`, y la de la carpeta de respaldos sin permiso, como root).
  Usa Testcontainers y necesita Docker.
- El CI (`.github/workflows/ci.yml`) compila sin advertencias (`-warnaserror`), corre las pruebas y construye el
  frontend en cada PR. Antes de dar algo por terminado, que pase también ahí.
- El dashboard consulta la trazabilidad por bin de salida o por lote (ADR 0013). Es por lote, no por bin de entrada:
  la fruta se mezcla en la línea.
- El dashboard tiene cuatro vistas, con la vista en el hash (`#/operacion`, `#/trazabilidad`, `#/tecnico`,
  `#/simulador`); funciona en monitor, pantalla táctil y teléfono. Operación muestra los bins en revisión del más viejo
  al más nuevo, hasta 100 y con el total, no solo los de las lecturas recientes, sin botones: se liberan o se rechazan
  con el botón del panel de Rochin y el PLC le manda la decisión a STR (ADR 0023).
- La vista Técnico muestra la salud de cada componente (STR, base, Sizer, PLC, ERP), la configuración sin secretos y
  cuándo no estuvo corriendo STR (`GET /api/status`, ADR 0016). La salud no llama al Sizer: sale de la base y de lo
  que `SizerCallGate`, el worker de suscripción y el endpoint del callback registran en `SizerConnectionStatus`. Si el
  callback funciona se sabe por el callback, no por el inbox, que también recibe lo que trae la recuperación. Las corridas quedan en
  `service_runs`, y la trazabilidad de un lote avisa si STR no corrió mientras estaba en la línea.
- Del contrato v1 del PLC (ADR 0019) están construidos, antes de que el mecatrónico lo valide, la recepción y el
  latido; tras la junta del 19 de diciembre, también la decisión del operador (`POST /reception/decisions`, guardada en
  `reception_decisions` y aplicada cuando llega su lectura si llegó antes, y mientras tanto visible en la vista Técnico
  y en el diagnóstico; un bin liberado sin lote registrado o un rechazo sobre un bin validado quedan rechazados, y uno
  que llega del CSV con `resent` queda «Liberado a mano (CSV)», contado en la vista Técnico, ADR 0023), el bin de salida con su salida
  (`POST /outbound-bins`), «No read» como lectura fallida y el `requestId` como número. El modo sin STR no lleva
  endpoint. La lectura (`POST /integrations/plc/v1/reception/reads`) entra
  al inbox con la clave `v1:estación:requestId`, despierta al `InboxProcessor` (`IInboxSignal`) y espera hasta
  `Plc:DecisionWaitMilliseconds` (3 s) para contestar `valid` o `review`; si no alcanza, `202`, y el PLC consulta el
  estado. El bin guarda el `requestId` (`UNIQUE (station, request_id)`), y el peso que trae ese id queda en su bin,
  esté como esté. Un id repetido con otro contenido responde `409`. El simulador del dashboard manda todo con el v1
  (estaciones `simulador` y `simulador-salida`), incluida la decisión del botón; Trazabilidad y Operación muestran la estación y el
  `requestId` de cada bin de entrada.
- Prueba de carga de la lectura v1 (`docs/pruebas/2026-12-14-carga-plc-v1.md`), en un contenedor y no en planta: con 1
  a 8 estaciones mandando de una lectura a la vez contesta en unos 0.1 s, y una ráfaga de hasta 400 se contesta
  completa en 3 s. Detrás de un mensaje que falla, la cola se detiene unos 20 s y las lecturas contestan `202`. La
  conexión de planta lleva `Maximum Pool Size=30` (`deploy/str.env.example`): con el pool por omisión, PostgreSQL le
  rechazaba conexiones al rol sin `SUPERUSER` y el PLC recibía `503`.
- Un peso que no queda en ningún bin se guarda en `unlinked_weights` (clave única por evento) y se ve en «Pesos sin
  lectura», en la vista Técnico; si su lectura llega después, se liga. Los requests del PLC rechazados (`400`, `409`)
  se guardan en la base (`rejected_requests`, los 1000 más recientes, sin clave única: es un registro, no un evento) y
  se ven en la vista Técnico y en el diagnóstico, también después de reiniciar STR. Si la base no responde, el PLC
  recibe su respuesta igual y el rechazo queda solo en el log.
- El latido, `POST /integrations/plc/v1/heartbeat`, guarda en memoria el último de cada estación
  (`PlcConnectionStatus`, como `SizerConnectionStatus`) y no pasa por el inbox: no cambia la trazabilidad. Si una
  estación deja de mandarlo por más de `Plc:HeartbeatTimeoutSeconds` (30 s), la vista Técnico pone al PLC en rojo hasta
  que vuelve, o hasta quitarla con «Quitar» (`DELETE /api/plc/heartbeats?station=…`), para una estación de prueba o
  una que ya no se usa. Con `Plc:Stations` solo acepta el latido de esas estaciones (en planta, las que acuerde el
  mecatrónico); sin la lista, cualquiera hasta 32. El cuerpo de cada evento del Sizer sale por el tiempo real solo a
  Soporte y Admin (`MonitorHub.TechnicalGroup`).
- La recuperación de eventos del Sizer lleva su propio cursor por tipo de evento (`inbox_recovery_cursors`, ADR 0017):
  hasta dónde no hay huecos. Empieza antes de la primera suscripción en el último id del Sizer, sin traer el
  historial, y avanza con lo que trae `GetEvents` (por tramos de `Sizer:RecoveryBatchSize`, 200 ids, guardando el cursor
  tras cada uno) y con lo que el callback entregó seguido. Con el callback bloqueado
  los eventos entran igual, y al volver el callback no se pierde el hueco. Si `Sizer:CallbackUrl` apunta a localhost
  y el Sizer está en otra máquina, la vista Técnico lo marca en rojo mientras no llegue nada por el callback.
- «Copiar diagnóstico», en la vista Técnico, junta en un texto la salud, lo que STR registró del Sizer, los cursores
  de la recuperación, los eventos sin procesar, los huecos y la configuración sin secretos (`GET /api/diagnostics`,
  ADR 0018). La guía de fallas por síntoma está en `docs/operacion.md`.
- El panel «Eventos del Sizer», en la vista Técnico, muestra lo que mandó el Sizer, tal como llegó, y qué hizo STR con
  cada evento. Lee el inbox (`GET /api/sizer-events`), no llama al Sizer, y solo consulta mientras su vista está abierta.
- La vista Técnico muestra si el respaldo está al día (ADR 0020): STR lista `Backup:Directory` (en planta
  `/var/backups/str`, del grupo `str`) y pone «Respaldo» en rojo si el último `str-*.dump` tiene más de
  `Backup:MaxAgeHours` (26 h) o si no puede leer la carpeta. No depende de la base ni abre los respaldos.
- En planta corre como servicio de systemd; la API autocontenida sirve también el dashboard (`Web:Root`) y la base se
  respalda a diario con `pg_dump` (`deploy/`, `docs/despliegue.md`, ADR 0015). Probado en un contenedor, no en el
  servidor de planta. Se actualiza con `deploy/update.sh` desde el paquete: comprueba antes de detener STR, respalda,
  migra, cambia los archivos y comprueba que arranque con el commit nuevo; deja la versión de antes en
  `/opt/str/anterior` para `--volver`. Probado con systemd real en un contenedor (Ubuntu 24.04, PostgreSQL 16). La guía completa,
  `docs/instalacion-planta.md`, se recorrió en un contenedor limpio el 27 de diciembre de 2026
  (`docs/pruebas/2026-12-27-instalacion-limpia.md`). Encontró que el script de migraciones de planta fallaba en
  `AddLotActivationOrder`, ya corregido; `MigrationScriptTests` corre ese script en una base vacía. Restaurar un respaldo todavía no es seguro con `Sizer:SubscribeOnStartup` encendida: los
  `PackComplete` recuperados se ligan con bins equivocados (`docs/despliegue.md`, «Respaldos»).
- HTTPS (ADR 0021): en planta STR escucha HTTPS en el 443 para las personas y HTTP en el 5080, que solo
  atiende `/integrations/*` y `/health` (lo demás se redirige a HTTPS), con un certificado de una autoridad propia (`deploy/certificados.sh`). La vista Técnico avisa antes
  de que venza («Certificado»). Es la fase 1 del diseño de seguridad
  (`docs/superpowers/specs/2026-12-17-seguridad-design.md`); las pantallas de la línea son la fase 3 (sin PIN) y las
  claves de equipos, la 4.
  Probado con systemd real en un contenedor, no en el servidor de planta.
- Usuarios y roles (ADR 0022, fase 2 de seguridad): ASP.NET Core Identity con cookie de mismo origen `__Host-str`; todo
  menos `/health` y `/integrations/*` pide sesión, y lo que cambia algo pide `X-STR-Request: 1`. Roles `Operador`,
  `Supervisor`, `Calidad`, `Duenos`, `Soporte`, `Admin`, con una política por grupo de endpoints
  (`Str.Api.Security.Policies`); el dashboard muestra solo las vistas del rol, más Usuarios y Bitácora. La sesión se
  cierra a los 30 min sin uso (los refrescos mandan `X-STR-Background: 1` y no cuentan) o a las 12 h, y en cada request
  se revisa que el usuario siga activo. Contraseña de 12 o más, sin las comunes; bloqueo de 5 intentos por 15 min, también para un nombre que no existe o está desactivado, para que el `423` no diga
  qué usuarios existen (`UnknownUserLockout`).
  La bitácora (`audit_log`) solo admite inserciones (trigger). El primer administrador se crea con `deploy/admin.sh`;
  `update.sh` comprueba con `/health/ready`. Por HTTP solo quedan `/integrations/*` y `/health`; lo demás va a HTTPS. El PLC todavía no manda clave (fase 4, M15). Registrar lotes pide Supervisor: el panel «Registrar
  lote» de Operación (solo con ese rol) acepta hasta 100 caracteres, sin caracteres de control, y lista los
  registrados que todavía no corren.
- El servidor de pruebas de la planta es Windows, con PostgreSQL en Docker Desktop (ADR 0027,
  `docs/instalacion-windows-pruebas.md`); producción sigue en Linux. STR corre ahí como servicio de Windows
  (`UseWindowsService`, que fuera de Windows no hace nada), con la configuración de `C:\STR\config\str.env` pasada al
  servicio por `deploy/windows/str.ps1`, que también crea el administrador y respalda. No se ha probado en Windows: en
  Linux se probaron el paquete `win-x64`, el compose, `str.ps1` con PowerShell 7 y su sintaxis contra Windows PowerShell 5.1.
- Pantallas de la planta (ADR 0024, fase 3 de seguridad, sin PIN): un administrador da de alta una pantalla (nombre
  único; Operación, Salud o las dos) en Usuarios y la registra desde el navegador de esa PC, que cambia su sesión por
  la de la pantalla: persistente, sin cierre por falta de uso, 30 días. Entra con un rol por vista
  (`Pantalla:operacion`, `Pantalla:salud`) y no cambia nada; `GET /api/health` le da solo el nombre y el color de cada componente, sin su mensaje.
  Revocarla la saca en su siguiente consulta y cierra su tiempo real (`StrUserIdProvider` agrupa sus conexiones como
  `device:id`). Tabla `devices`, nombre `UNIQUE`. En ellas Operación es el monitor de la línea (`LineMonitor`, ADR 0029),
  para leerlo de lejos: los 6 bins detenidos más viejos, con qué hacer según cómo está su lote ahora (`lotStatus` en
  `pendingReview`), sin tablas y sin bajar la página; sin conexión no afirma que no haya nada detenido.
- Resumen del día (ADR 0030), donde entra el rol `Duenos`: kilos que entraron, kilos empacados, bins de salida, bins
  detenidos y los lotes con actividad (`GET /api/summary/day`, política `Summary`). El día lo manda el navegador. Los
  totales de cada lote son de todo el lote y salen de `LotAsync`, los mismos de Trazabilidad. Mientras el destino del ERP
  sea `log`, dice que el ERP no está conectado. Un envío que solo fue al `log` nunca cuenta como enviado,
  ni aquí ni en Trazabilidad u Operación («sin ERP conectado», `ErpState.LogOnly`). Las cifras son una primera versión, por confirmar con los dueños.
- Temas de color (ADR 0028): seis, uno para toda la planta, que elige el rol `Duenos` en la vista «Apariencia»
  (`PUT /api/theme`, política `ChooseTheme`), con vista previa y en la bitácora. Se guarda en `plant_theme`, de una sola
  fila; `GET /api/theme` no pide sesión, porque el inicio de sesión también lleva el tema. Las pantallas abiertas cambian
  por el tiempo real. Verde, ámbar y rojo quieren decir lo mismo en todos; `ThemePaletteTests` revisa el contraste de
  `web/src/themes.css`. Un tema nuevo va también en `PlantTheme.Names` y `web/src/theme.ts`.
- Las tablas del dashboard usan `web/src/Table.tsx`: en el teléfono cada renglón es una tarjeta y se ven 5, con un botón
  para las demás. En Técnico, las listas vacías se juntan en «Sin nada que revisar»; lo que no se pudo consultar no
  cuenta como vacío. El nombre de la planta en el inicio de sesión es `Plant:Name` (`GET /api/plant`, sin sesión).
- Clave del callback del Sizer (ADR 0025, fase 4 de seguridad, primera parte): el último tramo de `Sizer:CallbackUrl`
  (`…/integrations/sizer/events/<clave>`). Con clave, el callback solo entra por esa ruta (`401` con otra clave, `404`
  sin ella); sin clave, la ruta sin clave sigue como antes y la vista Técnico lo dice. La clave sale enmascarada en
  Técnico, el diagnóstico y el log; el log de cada request de ASP.NET Core queda en advertencias (en código) y cada
  callback deja «Callback del Sizer recibido desde <IP>». Todo `/integrations` tiene un tope de 64 KB (`413`). Falta
  la clave del PLC (M15) y cerrar `/integrations` en el puerto HTTPS, que depende de por dónde mande el PLC por HTTPS.
- El panel «Simulador de la línea» (ADR 0026) va por `/api/sim/plc/v1/…` con la sesión (Soporte o Admin; el paso 0 registra el lote por `/api/sim/lots`), entra al inbox
  como las estaciones `simulador` y `simulador-salida` que pone el servidor, y cada paso queda en la bitácora. Viene
  apagado (`Simulator:Enabled`; en desarrollo lo enciende `launchSettings.json`): apagado, `/api/sim` da `404` y la
  vista no aparece; encendido, la salud muestra «Simulador» en rojo. En planta lo que manda se liga con los packs, bins
  y pesos reales, así que no se enciende en cuanto pase fruta. El dashboard ya no llama a `/integrations`. Los lotes se
  registran en Operación (E1 y E17 pueden cambiar de dónde salen). Detalle en `docs/despliegue.md`, «Pendiente».
- Defecto conocido, sin corregir en el contrato provisional (el v1 lo corrige si el PLC manda el id de la lectura con
  el peso): el peso de entrada no se liga a su propia lectura. Va a la lectura validada o
  liberada más antigua sin peso de la estación, y se salta las que están en revisión. Con el bin A en revisión:
  si ya se leyó un bin válido B, el peso de A cae en B, y el de B cae en A si ya se liberó o se descarta. Si no,
  el peso de A se descarta, y si A se libera, el peso del siguiente bin cae en A. El mecatrónico respondió que el PLC
  detiene el bin hasta que STR valida (11 de diciembre); falta confirmar el orden de lectura, validación y peso, y qué
  pasa con un bin en revisión (M5, M12), antes de corregirlo.
- Pendiente de diseño, sin corregir: con `Traceability:ActivateBatchesInSizer` encendida, si el Sizer falla o no
  responde al activar un lote, el evento se reintenta cada 2 s y se abandona tras `InboxProcessor.MaxAttempts` (10).
  Los reintentos ya respetan los 5 s entre llamadas al Sizer (`SizerCallGate`), pero siguen siendo llamadas en ciclo y
  hay que resolverlo, con el abandono, antes de encender la bandera. Los eventos siguientes se procesan sin él, y el peso de ese bin puede caer en otro. El evento
  abandonado aparece en el dashboard, pero no se puede reprocesar. Opciones: detener la cola en orden con espera
  creciente, mandar `ChangeBatch` al Sizer por un outbox propio, o reprocesar desde el dashboard. Depende de quién crea
  los lotes en el Sizer y de qué pasa con la línea si STR cae, preguntas abiertas con el encargado.
- Límite conocido: si el Sizer reinicia su numeración mientras STR está caído y la numeración nueva alcanza o rebasa
  el cursor de la recuperación, la recuperación no ve los eventos de la numeración nueva hasta ese id. Detectarlo
  depende de T2 (`docs/integraciones/sizer.md`): la prueba del simulador indica que `GetEvents` incluye sus extremos,
  pero falta confirmarlo con una llamada directa.
- Pendiente, sin corregir: liberar un bin de un lote cerrado lo reabre y, con `ActivateBatchesInSizer` encendida, lo
  vuelve a activar en el Sizer, que cambia de lote en toda la máquina y desplaza al lote que corría. Hay que decidirlo
  antes de encender la bandera (E2, E8).
- La documentación vive en `docs/`; empieza por `docs/README.md`.
- Probado con el simulador del Sizer el 3 de diciembre de 2026 (`docs/pruebas/2026-12-03-simulador-sizer/`): el
  callback llega en el formato que espera el parser, y `ChangeBatch` acepta solo el nombre. En la recuperación y en la
  re-suscripción no se perdió ni se repitió ningún `PackComplete`. Los dos defectos que encontró (la clave con
  `EventTime` y las llamadas seguidas) están corregidos (ADR 0014), sin volver a probar contra el simulador. Falta
  probar con fruta en los bin fillers, la activación desde STR con la bandera encendida y el Sizer real.

## Cómo trabajar aquí

- Cambios pequeños y verificados: compilar y correr las pruebas antes de dar algo por terminado.
- No dar por hecho lo que no se probó; decir qué se verificó y qué no.
- No ampliar el alcance: si aparece algo fuera de la tarea, anotarlo y preguntar.
- No hacer commit ni push sin que el usuario lo pida.
