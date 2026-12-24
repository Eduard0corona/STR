using Microsoft.Extensions.Options;
using Str.Application.Traceability;
using Str.Infrastructure.Monitoring;
using Str.Infrastructure.Queries;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Api.Status;

public sealed record RunInfo(DateTimeOffset StartedAt, string Version, string Environment);

/// <param name="Downtime">
/// Null si la base no respondió: no se sabe si hubo huecos, que no es lo mismo que no haberlos. Con eso el técnico
/// decide si pueden faltar lecturas o pesos de un periodo.
/// </param>
/// <param name="PlcHeartbeats">El último latido de cada estación del PLC en esta corrida; no depende de la base.</param>
/// <param name="PlcRejections">
/// Los últimos requests del PLC que STR rechazó, del más reciente al más viejo, aunque sean de antes del último arranque.
/// Null si la base no respondió: no es lo mismo que no haber ninguno.
/// </param>
public sealed record StatusResponse(
    DateTimeOffset CheckedAt,
    RunInfo Run,
    IReadOnlyList<ComponentHealth> Components,
    IReadOnlyList<Downtime>? Downtime,
    IReadOnlyList<ConfigSection> Config,
    IReadOnlyList<PlcHeartbeat> PlcHeartbeats,
    IReadOnlyList<PlcRejection>? PlcRejections);

/// <summary>Arma GET /api/status: la salud de cada componente, los huecos en que STR no corrió y su configuración.</summary>
public sealed class SystemStatus(
    StatusQueries queries,
    SizerConnectionStatus sizer,
    PlcConnectionStatus plc,
    PlcRejections rejections,
    BackupMonitor backup,
    BackupOptions backupOptions,
    CertificateMonitor certificate,
    ServiceRunRecorder run,
    IOptions<SizerOptions> sizerOptions,
    IOptions<PlcOptions> plcOptions,
    TraceabilityOptions trace,
    IConfiguration config,
    IHostEnvironment env,
    TimeProvider time,
    ILogger<SystemStatus> log,
    IOptions<SimulatorOptions>? simulator = null)
{
    /// <summary>Cuánto hacia atrás se muestran los huecos en que STR no estuvo corriendo.</summary>
    public static readonly TimeSpan DowntimeWindow = TimeSpan.FromDays(30);

    /// <summary>Cuántos rechazos del PLC se muestran en la vista Técnico.</summary>
    public const int RejectionsShown = 20;

    /// <summary>Los eventos abandonados de antes no cuentan: no se pueden reprocesar y dejarían el rojo para siempre.</summary>
    public static readonly TimeSpan AbandonedWindow = TimeSpan.FromDays(1);

    public async Task<StatusResponse> BuildAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var options = sizerOptions.Value;
        var heartbeats = plc.Snapshot();
        var heartbeatTimeout = TimeSpan.FromSeconds(plcOptions.Value.HeartbeatTimeoutSeconds);
        var components = new List<ComponentHealth>
        {
            new("str", "STR", HealthState.Ok, "Corriendo.", run.StartedAt),
        };
        IReadOnlyList<Downtime>? downtime = null;
        IReadOnlyList<PlcRejection>? plcRejections = null;

        try
        {
            var sizerActivity = await queries.SourceAsync(SizerEventIngestor.Source, now - AbandonedWindow, ct);
            var plcActivity = await queries.SourceAsync(PlcEventIngestor.Source, now - AbandonedWindow, ct);
            var outbox = await queries.OutboxAsync(ct);
            downtime = await queries.DowntimeAsync(now - DowntimeWindow, now, ct);
            plcRejections = await rejections.RecentAsync(RejectionsShown, ct);

            components.Add(HealthRules.Database(null));
            components.Add(HealthRules.Sizer(new SizerHealthInput(
                options.SubscribeOnStartup,
                !string.IsNullOrWhiteSpace(options.CallbackUrl),
                StatusConfig.SafeCallbackUrl(options.CallbackUrl),
                options.Events.Distinct().Count(),
                options.ResubscribeMinutes,
                sizer.Snapshot(),
                sizerActivity,
                run.StartedAt,
                SizerCallbackAddress.IsLocalWhileSizerIsRemote(options.BaseUrl, options.CallbackUrl),
                CallbackKeyRejected(options))));
            components.Add(HealthRules.Plc(new PlcHealthInput(plcActivity, heartbeats, now, heartbeatTimeout)));
            components.Add(HealthRules.Erp(outbox, trace.ErpDestination));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // El estado tiene que responder justo cuando la base falla: es cuando más se necesita.
            log.LogWarning(ex, "No se pudo consultar la base para el estado del dashboard");
            downtime = null;
            plcRejections = null;
            components.Add(HealthRules.Database(ex));
            components.Add(HealthRules.WithoutDatabase("sizer", "Sizer"));
            // El latido vive en memoria: si la red de planta se cae con la base, el aviso del PLC tiene que seguir.
            components.Add(HealthRules.Plc(new PlcHealthInput(null, heartbeats, now, heartbeatTimeout)));
            components.Add(HealthRules.WithoutDatabase("erp", "ERP"));
        }

        // Fuera del try: el respaldo no depende de la base, y su aviso importa más justo cuando la base falla.
        components.Add(HealthRules.Backup(backup.Check(), now, TimeSpan.FromHours(backupOptions.MaxAgeHours)));
        // También fuera: un certificado vencido deja sin dashboard aunque la base esté bien, y al revés.
        components.Add(HealthRules.Certificate(certificate.Check(), now));
        if (simulator?.Value.Enabled == true) components.Add(HealthRules.SimulatorOn());

        return new StatusResponse(
            now,
            new RunInfo(run.StartedAt, run.Version, env.EnvironmentName),
            components,
            downtime,
            StatusConfig.Build(options, plcOptions.Value, trace, backupOptions, config, env),
            heartbeats,
            plcRejections);
    }

    /// <summary>Por qué el endpoint rechaza todo callback con esta configuración; null si lo acepta.</summary>
    internal static string? CallbackKeyRejected(SizerOptions options) =>
        string.IsNullOrWhiteSpace(options.CallbackUrl) ? null
        : options.CallbackUrlUnreadable ? "no se pudo leer la clave de Sizer:CallbackUrl (otra ruta o un prefijo)"
        : options.CallbackKey is { Length: < SizerOptions.MinCallbackKeyLength } k
            ? $"la clave tiene {k.Length} caracteres y pide al menos {SizerOptions.MinCallbackKeyLength}"
        : null;
}
