using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Str.Api.Hubs;
using Str.Api.Security;
using Str.Api.Status;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Domain.Traceability;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Queries;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Api;

public sealed record RegisterLotRequest(string Code);
public sealed record SimulatedPackRequest(int OutletId, int FruitCount, decimal WeightKg);

public static class Endpoints
{
    // 25 y no 24: el día en que cambia el horario puede durar una hora más.
    private static readonly TimeSpan MaxSummaryPeriod = TimeSpan.FromHours(25);
    private const int MaxSummaryLots = 50;

    public static void MapStrEndpoints(this WebApplication app)
    {
        MapHealth(app);

        MapIntegrations(app);
        MapOperator(app);
        MapPlcStations(app).RequireAuthorization(Policies.Technical);
        MapQueries(app);
        UserAdminEndpoints.Map(app);
        DeviceEndpoints.Map(app);
        AuditEndpoints.Map(app);
        ThemeEndpoints.Map(app);
        SimulatorEndpoints.Map(app);
        if (app.Environment.IsDevelopment()) MapSimulation(app);
        // Sin sesión no hay tiempo real: los avisos dicen qué bins y lotes cambian.
        app.MapHub<MonitorHub>("/hubs/monitor").RequireAuthorization(Policies.ViewOperation);
    }

    internal static void MapHealth(WebApplication app)
    {
        app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

        // Para update.sh, que corre en el mismo servidor: si alcanza la base y qué versión corre, sin sesión. Desde la red
        // no existe, para no anunciar la versión a quien no ha iniciado sesión.
        app.MapGet("/health/ready", async (HttpContext http, StrDbContext db, CancellationToken ct) =>
        {
            if (http.Connection.RemoteIpAddress is not { } ip || !System.Net.IPAddress.IsLoopback(ip)) return Results.NotFound();
            var database = await db.Database.CanConnectAsync(ct) ? "ok" : "error";
            return Results.Ok(new { database, version = Str.Infrastructure.Monitoring.AppVersion.Current });
        }).AllowAnonymous();
    }

    private static async Task<string> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }

    private static async Task<IResult> IngestSizerCallbackAsync(HttpRequest request, SizerEventIngestor ingestor,
        SizerConnectionStatus status, ILogger log, CancellationToken ct)
    {
        // Para el estado del dashboard: el Sizer alcanzó la dirección del callback, venga lo que venga en el cuerpo.
        status.CallbackReceived();
        // La línea que dice en el log que el Sizer está mandando (despliegue.md, «Si no llegan eventos del Sizer»). El
        // log de cada request ya no la da: lleva la ruta, y la ruta lleva la clave.
        log.LogInformation("Callback del Sizer recibido desde {Ip}.", request.HttpContext.Connection.RemoteIpAddress);
        await ingestor.IngestAsync(await ReadBodyAsync(request, ct), ct);
        return Results.Ok();
    }

    // Entradas de los equipos: guardar en inbox y responder de inmediato. Nunca procesar aquí.
    internal static void MapIntegrations(WebApplication app)
    {
        // El callback del Sizer. Con clave en Sizer:CallbackUrl (ADR 0025), solo entra por su ruta con esa clave; la ruta
        // sin clave contesta 404, como si no existiera. Sin clave configurada, la ruta sin clave sigue como antes.
        app.MapPost(SizerOptions.CallbackPath, async (HttpRequest request, SizerEventIngestor ingestor,
            SizerConnectionStatus status, IOptions<SizerOptions> options, ILogger<SizerEventIngestor> log, CancellationToken ct) =>
            !options.Value.AcceptsCallbackWithoutKey
                ? Results.NotFound()
                : await IngestSizerCallbackAsync(request, ingestor, status, log, ct)).AllowAnonymous();

        // {**key}: la clave puede traer «/» (una de base64), y el ruteo la entrega completa.
        app.MapPost(SizerOptions.CallbackPath + "/{**key}", async (string key, HttpRequest request, SizerEventIngestor ingestor,
            SizerConnectionStatus status, IOptions<SizerOptions> options, ILogger<SizerEventIngestor> log, CancellationToken ct) =>
        {
            var expected = options.Value.CallbackKey;
            if (expected is null) return Results.NotFound();
            if (expected.Length < SizerOptions.MinCallbackKeyLength)
            {
                log.LogWarning("La clave de Sizer:CallbackUrl tiene menos de {Min} caracteres: se rechaza el callback hasta cambiarla.",
                    SizerOptions.MinCallbackKeyLength);
                return Results.Unauthorized();
            }
            // Como CallbackKey: una «/» al final de Sizer:CallbackUrl no es parte de la clave, y el Sizer manda con ella.
            key = key.TrimEnd('/');
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(expected)))
            {
                // Sin la clave en el log: ni la buena ni la que llegó, que puede ser la vieja tras cambiarla.
                log.LogWarning("Callback del Sizer con una clave equivocada desde {Ip}: no se guardó.",
                    request.HttpContext.Connection.RemoteIpAddress);
                return Results.Unauthorized();
            }
            return await IngestSizerCallbackAsync(request, ingestor, status, log, ct);
        }).AllowAnonymous();

        app.MapPost("/integrations/plc/events", async (HttpRequest request, PlcEventIngestor ingestor,
            PlcRejections rejections, CancellationToken ct) =>
        {
            var result = await ingestor.IngestAsync(await ReadBodyAsync(request, ct), ct);
            if (result.Accepted) return Results.Ok(new { accepted = true, duplicate = result.Duplicate });
            await rejections.RecordAsync("POST /integrations/plc/events", 400, result.Station, result.EventId, result.Error ?? "");
            return Results.BadRequest(new { accepted = false, error = result.Error });
        }).AllowAnonymous();

        // Contrato v1 (ADR 0019). La lectura espera a que el InboxProcessor la procese para contestar la decisión.
        app.MapPost("/integrations/plc/v1/reception/reads", async (HttpRequest request, PlcReception reception,
            ILogger<PlcReception> log, CancellationToken ct) =>
            await PlcReplyAsync(async () => await reception.ReadAsync(await ReadBodyAsync(request, ct), ct), log, ct)).AllowAnonymous();

        app.MapGet("/integrations/plc/v1/reception/reads/{station}/{requestId}", async (string station, string requestId,
            PlcReception reception, ILogger<PlcReception> log, CancellationToken ct) =>
            await PlcReplyAsync(() => reception.ReadStatusAsync(station, requestId, ct), log, ct)).AllowAnonymous();

        app.MapPost("/integrations/plc/v1/reception/decisions", async (HttpRequest request, PlcReception reception,
            ILogger<PlcReception> log, CancellationToken ct) =>
            await PlcReplyAsync(async () => await reception.DecisionAsync(await ReadBodyAsync(request, ct), ct), log, ct)).AllowAnonymous();

        app.MapPost("/integrations/plc/v1/outbound-bins", async (HttpRequest request, PlcReception reception,
            ILogger<PlcReception> log, CancellationToken ct) =>
            await PlcReplyAsync(async () => await reception.OutboundBinAsync(await ReadBodyAsync(request, ct), ct), log, ct)).AllowAnonymous();

        app.MapPost("/integrations/plc/v1/reception/weights", async (HttpRequest request, PlcReception reception,
            ILogger<PlcReception> log, CancellationToken ct) =>
            await PlcReplyAsync(async () => await reception.WeightAsync(await ReadBodyAsync(request, ct), ct), log, ct)).AllowAnonymous();

        // Latido del PLC (contrato v1, ADR 0019). No es un evento: no cambia la trazabilidad y repetirlo no duplica
        // nada, así que no pasa por el inbox. Solo dice que la comunicación con esa estación está viva.
        app.MapPost("/integrations/plc/v1/heartbeat", async (HttpRequest request, PlcConnectionStatus status,
            PlcRejections rejections, TimeProvider time, CancellationToken ct) =>
        {
            const string endpoint = "POST /integrations/plc/v1/heartbeat";
            var parsed = PlcHeartbeatParser.Parse(await ReadBodyAsync(request, ct));
            var error = parsed.Error
                ?? (status.Accepts(parsed.Station!) ? null
                    : $"La estación {parsed.Station} no está en Plc:Stations: STR solo acepta el latido de las estaciones configuradas.")
                ?? (status.HeartbeatReceived(parsed.Station!) ? null
                    : $"STR ya registra el latido de {PlcConnectionStatus.MaxStations} estaciones y no acepta otra " +
                      "hasta que se quite una con «Quitar» en la vista Técnico o se reinicie STR.");
            if (error is null) return Results.Ok(new { serverTime = time.GetUtcNow() });
            await rejections.RecordAsync(endpoint, 400, parsed.Station, null, error);
            return Results.BadRequest(new { error });
        }).AllowAnonymous();
    }

    // El contrato promete 503 cuando STR no pudo atender el request (la base caída, por ejemplo): el PLC lo guarda en su
    // CSV y lo reenvía con el mismo requestId, que el inbox reconoce si alcanzó a entrar. Un 500 sin cuerpo podría
    // tomarse por un request mal formado, que el PLC no reenvía, y el evento se perdería.
    internal static async Task<IResult> PlcReplyAsync(Func<Task<PlcReply>> call, ILogger log, CancellationToken ct)
    {
        try
        {
            var reply = await call();
            return Results.Json(reply.Body, statusCode: reply.StatusCode);
        }
        // Solo el tope: un 408 de Kestrel (el cuerpo llegó demasiado lento) es de la red, y sigue al 503 de «reenvíalo».
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            // Un cuerpo de más de 64 KB que llegó por partes (IntegrationLimits): con 503 el PLC lo reenviaría de su CSV
            // para siempre, y como reenvía en orden, detendría lo que viene detrás. No se arregla reenviando.
            return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogError(ex, "No se pudo atender un request del contrato v1 del PLC");
            return Results.Json(new { error = "STR no pudo atender el request. Reenvíalo con el mismo requestId." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    // Acciones que cambian la trazabilidad: quedan a nombre de quien inició sesión (su nombre de usuario, que no cambia),
    // y su entrada de bitácora se guarda en la misma transacción que el cambio.
    private static void MapOperator(WebApplication app)
    {
        app.MapPost("/api/lots", RegisterLotAsync).RequireAuthorization(Policies.RegisterLots);
    }

    /// <summary>
    /// Registrar un lote esperado. Lo usan el panel «Registrar lote» de Operación (Supervisor) y el paso 0 del Simulador
    /// (Soporte o Admin, con el interruptor encendido): el mismo registro, con la misma bitácora.
    /// </summary>
    internal static Task<IResult> RegisterLotAsync(RegisterLotRequest request, HttpContext http, TraceabilityService service,
        StrDbContext db, AuditLog audit, IRealtimeNotifier notifier, CancellationToken ct) =>
            RegisterLotOnceAsync(db, request.Code, ct, () => RunAsync(db, notifier, ct, async () =>
            {
                var code = request.Code ?? "";
                var lot = await service.RegisterLotAsync(code, DateTimeOffset.UtcNow, ct);
                // Registrar un lote que ya existe no cambia nada (doble clic, o alguien más ya lo registró): no se anota, o
                // la bitácora tendría dos responsables para un solo registro. Un lote nuevo no tiene id antes de guardarse.
                var created = lot.Id == 0;
                if (created)
                    audit.Add(new AuditEvent(AuditActions.LotRegistered, "ok", UserName: UserOf(http), Target: lot.Code, Ip: IpOf(http)));
                // El panel arma su aviso con esto y no con el overview, que solo trae los 20 lotes más recientes: un lote
                // cerrado hace días no cambia al registrarlo otra vez, y sus bins siguen en revisión.
                return new { ok = true, created, code = lot.Code, status = lot.Status };
            }));

    /// <summary>
    /// Dos supervisores que registran el mismo lote nuevo a la vez lo ven nuevo los dos, y el UNIQUE de lots.code hace
    /// fallar al segundo al guardar. No es un error: el lote quedó registrado, por el otro. Se contesta como un registro
    /// repetido, sin su entrada de bitácora, que cayó con la transacción.
    /// </summary>
    private static async Task<IResult> RegisterLotOnceAsync(
        StrDbContext db, string? requestedCode, CancellationToken ct, Func<Task<IResult>> register)
    {
        try
        {
            return await register();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_lots_code" })
        {
            // Lo que quedó sin guardar (el lote y su entrada de bitácora) no debe ir en otro SaveChanges de este request.
            db.ChangeTracker.Clear();
            var code = (requestedCode ?? "").Trim();
            var lot = await db.Lots.AsNoTracking().SingleAsync(l => l.Code == code, ct);
            return Results.Ok(new { ok = true, created = false, code = lot.Code, status = lot.Status });
        }
    }

    // Deja de vigilar el latido de una estación: una de prueba o una que se retira dejaría al PLC en rojo hasta reiniciar
    // STR. No toca la trazabilidad, y si la estación vuelve a mandar latido, aparece otra vez. La estación va en la
    // consulta y no en la ruta: PlcIds acepta «.» y «..», y el navegador los toma como segmentos de punto y manda el
    // request a otra ruta, aunque vayan codificados.
    internal static RouteHandlerBuilder MapPlcStations(WebApplication app)
    {
        return app.MapDelete("/api/plc/heartbeats", (string? station, PlcConnectionStatus status,
            ILogger<PlcConnectionStatus> log) =>
        {
            if (string.IsNullOrEmpty(station))
                return Results.BadRequest(new { ok = false, error = "Falta station." });
            // «missing» distingue este 404 del de una ruta que no existe, que no trae cuerpo.
            if (!status.Forget(station))
                return Results.NotFound(new { ok = false, missing = true, error = "STR no tiene latido de esa estación." });
            log.LogInformation("Se quitó del latido la estación {Station} desde el dashboard", station);
            return Results.Ok(new { ok = true });
        });
    }

    // Las políticas ya exigen sesión: sin nombre no se llega aquí.
    private static string UserOf(HttpContext http) =>
        http.User.Identity?.Name ?? throw new InvalidOperationException("Sin usuario en la sesión.");

    private static string? IpOf(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    private static Task<IResult> RunAsync(
        IStrDbContext db, IRealtimeNotifier notifier, CancellationToken ct, Func<Task> action) =>
        RunAsync<object>(db, notifier, ct, async () =>
        {
            await action();
            return new { ok = true };
        });

    /// <summary>Como el de arriba, pero contesta con lo que devuelve la acción, ya confirmado.</summary>
    private static async Task<IResult> RunAsync<T>(
        IStrDbContext db, IRealtimeNotifier notifier, CancellationToken ct, Func<Task<T>> action)
    {
        try
        {
            var result = await action();
            await db.SaveChangesAsync(ct);
            await notifier.FlushAsync(ct);
            return Results.Ok(result);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { ok = false, error = ex.Message });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or HttpRequestException)
        {
            return Results.BadRequest(new { ok = false, error = ex.Message });
        }
    }

    private static void MapQueries(WebApplication app)
    {
        app.MapGet("/api/overview", async (StrDbContext db, TraceabilityQueries queries, TimeProvider time, CancellationToken ct) =>
        {
            var lots = await db.Lots.AsNoTracking()
                .OrderByDescending(l => l.Id).Take(20)
                .Select(l => new { l.Id, l.Code, l.Status, l.SizerBatchId, l.CreatedAt, l.ActivatedAt, l.ClosedAt })
                .ToListAsync(ct);

            var inboundBins = await db.InboundBins.AsNoTracking()
                .OrderByDescending(b => b.Id).Take(30)
                .Select(b => new
                {
                    b.Id, b.Station, b.RequestId, b.LotCode, b.Status, b.ReviewReason, b.NetWeightKg, b.ReadAt, b.ReviewedBy,
                })
                .ToListAsync(ct);

            var packs = await db.Packs.AsNoTracking()
                .OrderByDescending(p => p.Id).Take(30)
                .Select(p => new
                {
                    p.Id, p.SizerPackId, p.OutletId, p.OutletName, p.ProductName, p.FruitCount, p.SizerWeightKg, p.ReceivedAt,
                    BinCode = p.OutboundBin != null ? p.OutboundBin.BinCode : null,
                    Lots = p.Lots.Select(l => new { l.SizerBatchId, l.BatchName, l.FruitCount, l.WeightKg }).ToList(),
                })
                .ToListAsync(ct);

            var outboundBins = await queries.RecentOutboundBinsAsync(30, ct);
            var pendingReview = await queries.PendingReviewAsync(100, ct);
            var unlinkedWeights = await queries.UnlinkedWeightsAsync(50, ct);
            var waitingDecisions = await queries.WaitingDecisionsAsync(50, ct);
            var notedDecisions = await queries.NotedDecisionsAsync(20, ct);
            var csvReads = await queries.CsvReadsAsync(20, time.GetUtcNow(), ct);
            var activeLots = await queries.ActiveLotsAsync(ct);

            var outbox = await db.Outbox.AsNoTracking()
                .OrderByDescending(m => m.Id).Take(20)
                .Select(m => new { m.Id, m.Destination, m.MessageType, m.IdempotencyKey, m.CreatedAt, m.ProcessedAt, m.Attempts, m.LastError, m.Payload })
                .ToListAsync(ct);

            var inboxPending = await db.Inbox.CountAsync(m => m.ProcessedAt == null, ct);
            var inboxFailed = await db.Inbox.AsNoTracking()
                .Where(m => m.ProcessedAt == null && m.Attempts > 0)
                .OrderByDescending(m => m.Id).Take(10)
                .Select(m => new { m.Id, m.Source, m.EventType, m.Attempts, m.LastError })
                .ToListAsync(ct);

            return Results.Ok(new
            {
                lots, activeLots, inboundBins, pendingReview, unlinkedWeights, waitingDecisions, notedDecisions, csvReads, packs,
                outboundBins, outbox, inboxPending, inboxFailed,
            });
        }).RequireAuthorization(Policies.ViewOperation);

        // Trazabilidad. El código va en la query string y no en la ruta: un código de lote podría traer «/».
        app.MapGet("/api/trace/outbound-bin", async (string? code, TraceabilityQueries queries, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Falta el código del bin." });
            var matches = await queries.OutboundBinAsync(code, ct);
            return matches.Count == 0
                ? Results.NotFound(new { error = $"No hay un bin de salida con el código {code.Trim()}." })
                : Results.Ok(new { binCode = code.Trim(), matches });
        }).RequireAuthorization(Policies.Trace);
        app.MapGet("/api/trace/lot", async (string? code, TraceabilityQueries queries, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Falta el código del lote." });
            var trace = await queries.LotAsync(code, ct);
            return trace is null
                ? Results.NotFound(new { error = $"No hay datos del lote {code.Trim()}." })
                : Results.Ok(trace);
        }).RequireAuthorization(Policies.Trace);

        // El resumen del día de los dueños (ADR 0030). El día lo manda el navegador, que sabe a qué hora empieza en la
        // planta: el servidor puede estar en UTC. Con un tope, para que nadie pida un año entero de lotes.
        app.MapGet("/api/summary/day", async (DateTimeOffset? from, DateTimeOffset? to, TraceabilityQueries queries,
            TraceabilityOptions options, CancellationToken ct) =>
        {
            if (from is not { } f || to is not { } t || t <= f || t - f > MaxSummaryPeriod)
                return Results.BadRequest(new { error = "El resumen es de un día: manda from y to, con 25 horas como máximo." });
            var day = await queries.DayAsync(f, t, MaxSummaryLots, options.ErpDestination, ct);
            // «log» no es un ERP: solo escribe en el log. Decir «enviado al ERP» sería falso (E10).
            return Results.Ok(new { day, erpConnected = options.ErpDestination != "log" });
        }).RequireAuthorization(Policies.Summary);

        // Salud de cada componente, huecos en que STR no corrió y configuración sin secretos. No llama al Sizer ni al
        // PLC: lee la base de STR y lo que STR registró de sus propias llamadas, así que el dashboard puede refrescarlo.
        app.MapGet("/api/status", async (SystemStatus status, CancellationToken ct) => Results.Ok(await status.BuildAsync(ct))).RequireAuthorization(Policies.Technical);

        // Solo el nombre y el color de cada componente, para una pantalla de salud en la planta o un supervisor. Sin el
        // mensaje: lleva la URL del callback, la carpeta de respaldos, la ruta del certificado y errores internos, que
        // cualquiera vería en el monitor de la línea (decisión del usuario, 23 de diciembre). El detalle está en Técnico.
        app.MapGet("/api/health", async (SystemStatus status, CancellationToken ct) =>
        {
            var full = await status.BuildAsync(ct);
            return Results.Ok(new
            {
                full.CheckedAt,
                Components = full.Components.Select(c => new HealthColor(c.Key, c.Name, c.State)).ToList(),
            });
        }).RequireAuthorization(Policies.Health);

        // Lo mismo en texto, con lo que registró del Sizer y los eventos sin procesar, para copiarlo y mandarlo a
        // soporte. Tampoco llama al Sizer ni lleva secretos.
        app.MapGet("/api/diagnostics", async (bool? download, DiagnosticReport report, HttpContext http, TimeProvider time,
            CancellationToken ct) =>
        {
            var text = await report.BuildAsync(ct);
            if (download == true)
                http.Response.Headers.ContentDisposition =
                    $"attachment; filename=\"str-diagnostico-{time.GetUtcNow():yyyyMMdd-HHmm}.txt\"";
            return Results.Text(text, "text/plain; charset=utf-8");
        }).RequireAuthorization(Policies.Technical);

        // Lo que mandó el Sizer, leído del inbox. No llama al Sizer, así que el dashboard puede refrescarlo seguido.
        app.MapGet("/api/sizer-events", async (string? type, int? limit, SizerEventsQuery query, CancellationToken ct) =>
            Results.Ok(await query.LatestAsync(type, limit ?? SizerEventsQuery.DefaultLimit, ct))).RequireAuthorization(Policies.Technical);

        // Lecturas de diagnóstico contra el Sizer. Uso manual, no en ciclos.
        app.MapGet("/api/sizer/staged-batches", async (ISizerGateway sizer, CancellationToken ct) =>
            Results.Content(await sizer.GetStagedBatchesJsonAsync(ct), "application/json")).RequireAuthorization(Policies.Technical);
        app.MapGet("/api/sizer/outlets", async (ISizerGateway sizer, CancellationToken ct) =>
            Results.Content(await sizer.GetOutletsJsonAsync(ct), "application/json")).RequireAuthorization(Policies.Technical);
    }

    // Solo en desarrollo: fabrica un PackComplete con la forma documentada del Sizer,
    // para probar el flujo completo sin depender del simulador de TOMRA.
    private static void MapSimulation(WebApplication app)
    {
        app.MapPost("/api/sim/pack-complete", async (SimulatedPackRequest request, StrDbContext db,
            SizerEventIngestor ingestor, CancellationToken ct) =>
        {
            var lot = await db.Lots.AsNoTracking()
                .Where(l => l.Status == LotStatus.Active)
                .OrderByDescending(l => l.ActivatedAt)
                .FirstOrDefaultAsync(ct);
            if (lot is null)
                return Results.BadRequest(new { ok = false, error = "No hay un lote activo. Lee primero un código de lote válido." });

            var batchId = lot.SizerBatchId ?? (int)lot.Id;
            var batchGuid = lot.SizerBatchGuid ?? new Guid((int)lot.Id, 0, 0, new byte[8]);
            var packId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var decigrams = ((long)(request.WeightKg * 10000m)).ToString();

            var args = new Dictionary<string, string>
            {
                ["PackId"] = packId.ToString(),
                ["BatchId"] = batchId.ToString(),
                ["BatchGuid"] = batchGuid.ToString(),
                ["BatchName"] = lot.Code,
                ["OutletId"] = request.OutletId.ToString(),
                ["OutletName"] = $"BF{request.OutletId}",
                ["ProductName"] = "Simulado",
                ["PackCount"] = request.FruitCount.ToString(),
                ["PackWeightDecigrams"] = decigrams,
                ["BatchIds"] = batchId.ToString(),
                ["BatchNames"] = lot.Code,
                ["FruitCounts"] = request.FruitCount.ToString(),
                ["FruitWeightsDecigrams"] = decigrams,
            };
            var body = JsonSerializer.Serialize(new
            {
                Id = packId,
                EventName = "PackComplete",
                EventTime = DateTimeOffset.Now.ToString("O"),
                EventArgs = args,
            });

            var added = await ingestor.IngestAsync(body, ct);
            return Results.Ok(new { ok = true, added });
        }).RequireAuthorization(Policies.Simulator)
            .AddEndpointFilter(async (context, next) =>
                context.HttpContext.RequestServices.GetRequiredService<IOptions<SimulatorOptions>>().Value.Enabled
                    ? await next(context)
                    : Results.NotFound());
    }
}

/// <summary>Lo que ve una pantalla de salud de cada componente: nombre y color, sin el mensaje de Técnico.</summary>
public sealed record HealthColor(string Key, string Name, Str.Api.Status.HealthState State);
