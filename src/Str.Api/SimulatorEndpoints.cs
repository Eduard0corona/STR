using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Str.Api.Security;
using Str.Infrastructure.Audit;
using Str.Integrations.Plc;

namespace Str.Api;

/// <summary>El interruptor del Simulador de la línea. Apagado por omisión: en planta solo se enciende a propósito.</summary>
public sealed class SimulatorOptions
{
    public const string Section = "Simulator";
    public const string EnabledKey = "Simulator:Enabled";
    public bool Enabled { get; set; }
}

/// <summary>
/// El Simulador de la línea por HTTPS y con sesión (plan de seguridad, tarea 20): manda lo mismo que el PLC por el
/// contrato v1, por el inbox con clave única, pero a nombre de quien inició sesión y anotado en la bitácora. Así el
/// dashboard ya no necesita /integrations, que es solo para equipos. La estación la pone el servidor: el Simulador no
/// puede hacerse pasar por una estación real.
/// </summary>
public static class SimulatorEndpoints
{
    public const string ReceptionStation = "simulador";
    public const string OutboundStation = "simulador-salida";
    public const string Prefix = "/api/sim";

    public static void Map(WebApplication app)
    {
        // Apagado, ni un administrador lo ve: 404, como si no existiera.
        var root = app.MapGroup(Prefix).RequireAuthorization(Policies.Simulator)
            .AddEndpointFilter(async (context, next) =>
                context.HttpContext.RequestServices.GetRequiredService<IOptions<SimulatorOptions>>().Value.Enabled
                    ? await next(context)
                    : Results.NotFound());

        // Paso 0: el lote esperado. Registrar lotes en Operación pide Supervisor; aquí lo hace quien usa el Simulador.
        root.MapPost("/lots", Endpoints.RegisterLotAsync);

        var sim = root.MapGroup("/plc/v1");

        sim.MapPost("/reception/reads", (HttpContext http, PlcReception reception, AuditLog audit, ILogger<PlcReception> log,
            CancellationToken ct) => StepAsync(http, audit, log, ReceptionStation, "lectura", body => reception.ReadAsync(body, ct), ct));
        sim.MapGet("/reception/reads/{requestId}", (string requestId, PlcReception reception, ILogger<PlcReception> log,
            CancellationToken ct) => Endpoints.PlcReplyAsync(() => reception.ReadStatusAsync(ReceptionStation, requestId, ct), log, ct));
        sim.MapPost("/reception/weights", (HttpContext http, PlcReception reception, AuditLog audit, ILogger<PlcReception> log,
            CancellationToken ct) => StepAsync(http, audit, log, ReceptionStation, "peso", body => reception.WeightAsync(body, ct), ct));
        sim.MapPost("/reception/decisions", (HttpContext http, PlcReception reception, AuditLog audit, ILogger<PlcReception> log,
            CancellationToken ct) => StepAsync(http, audit, log, ReceptionStation, "decisión", body => reception.DecisionAsync(body, ct), ct));
        sim.MapPost("/outbound-bins", (HttpContext http, PlcReception reception, AuditLog audit, ILogger<PlcReception> log,
            CancellationToken ct) => StepAsync(http, audit, log, OutboundStation, "bin de salida", body => reception.OutboundBinAsync(body, ct), ct));
    }

    private static async Task<IResult> StepAsync(HttpContext http, AuditLog audit, ILogger log, string station, string step,
        Func<string, Task<PlcReply>> call, CancellationToken ct)
    {
        string body;
        using (var reader = new StreamReader(http.Request.Body, Encoding.UTF8))
            body = await reader.ReadToEndAsync(ct);
        string? requestId = null;
        IResult result;
        // Solo un objeto JSON que se pudo leer sigue: pasar el cuerpo tal cual dejaría pasar una estación que el servidor
        // no pudo reemplazar.
        if (TryParseObject(body) is not { } json)
            result = Results.BadRequest(new { error = "El cuerpo tiene que ser un objeto JSON, sin propiedades repetidas." });
        else
        {
            // El contrato v1 lee el JSON sin distinguir mayúsculas y se queda con la última propiedad repetida: con solo
            // reemplazar «station», un «Station» después ganaría, y el Simulador mandaría a nombre de una estación real.
            foreach (var key in json.Select(p => p.Key).Where(k => k.Equals("station", StringComparison.OrdinalIgnoreCase)).ToList())
                json.Remove(key);
            json["station"] = station;
            requestId = json.LastOrDefault(p => p.Key.Equals("requestId", StringComparison.OrdinalIgnoreCase)).Value?.ToString();
            var accepted = json.ToJsonString();
            result = await Endpoints.PlcReplyAsync(() => call(accepted), log, ct);
        }
        var status = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
        try
        {
            await audit.RecordNowAsync(new AuditEvent(AuditActions.SimulatorStep, status.ToString(),
                UserName: http.User.Identity?.Name, Target: $"{station}:{requestId}",
                Ip: http.Connection.RemoteIpAddress?.ToString(), Detail: step), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // La respuesta del paso ya está decidida (un 503 con la base caída, o el paso guardado): la bitácora que no
            // se pudo escribir no la cambia por un 500.
            log.LogError(ex, "No se pudo anotar en la bitácora un paso del Simulador ({Step}, {Station}:{RequestId})",
                step, station, requestId);
        }
        return result;
    }

    private static JsonObject? TryParseObject(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject json) return null;
            // Recorrerlo lo materializa: una propiedad repetida tal cual lanza aquí, y no después.
            _ = json.Count;
            return json;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException)
        {
            return null;
        }
    }
}
