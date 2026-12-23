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
        // Un cuerpo que no es un objeto JSON sigue tal cual: el contrato v1 lo rechaza con su propio 400.
        if (TryParseObject(body) is { } json)
        {
            json["station"] = station;
            requestId = json["requestId"]?.ToString();
            body = json.ToJsonString();
        }
        var result = await Endpoints.PlcReplyAsync(() => call(body), log, ct);
        var status = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
        await audit.RecordNowAsync(new AuditEvent(AuditActions.SimulatorStep, status.ToString(),
            UserName: http.User.Identity?.Name, Target: $"{station}:{requestId}",
            Ip: http.Connection.RemoteIpAddress?.ToString(), Detail: step), ct);
        return result;
    }

    private static JsonObject? TryParseObject(string body)
    {
        try
        {
            return JsonNode.Parse(body) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
