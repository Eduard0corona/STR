using System.Text.Json;
using System.Text.RegularExpressions;

namespace Str.Integrations.Plc;

public sealed class PlcOptions
{
    public const string SectionName = "Plc";

    /// <summary>
    /// Sin latido en este tiempo, la vista Técnico marca al PLC sin comunicación. PENDIENTE: el contrato propone un
    /// latido cada 10 s; falta que el mecatrónico confirme cada cuánto lo manda (M10).
    /// </summary>
    public int HeartbeatTimeoutSeconds { get; set; } = 30;
}

/// <summary>El último latido que mandó una estación del PLC en esta corrida de STR.</summary>
public sealed record PlcHeartbeat(string Station, DateTimeOffset ReceivedAt);

/// <summary>
/// Cuándo llegó el último latido de cada estación del PLC (contrato v1, ADR 0019). Con él se distingue una línea
/// parada, que sigue mandando latidos, de un PLC que perdió la comunicación con STR. El latido no cambia la
/// trazabilidad y repetirlo no duplica nada, así que no pasa por el inbox: como el callback del Sizer en
/// SizerConnectionStatus, vive en memoria y empieza vacío en cada arranque de STR.
/// </summary>
public sealed class PlcConnectionStatus(TimeProvider time)
{
    /// <summary>
    /// Cuántas estaciones se registran. Las estaciones las acuerda el mecatrónico y son pocas; el tope evita que
    /// cualquiera en la red llene la memoria mandando nombres distintos, porque el endpoint no tiene usuarios (E3).
    /// </summary>
    public const int MaxStations = 32;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, PlcHeartbeat> _heartbeats = new(StringComparer.Ordinal);

    /// <summary>Registra el latido. Devuelve false si es una estación nueva y ya se llegó a <see cref="MaxStations"/>.</summary>
    public bool HeartbeatReceived(string station)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (!_heartbeats.ContainsKey(station) && _heartbeats.Count >= MaxStations) return false;
            _heartbeats[station] = new PlcHeartbeat(station, now);
            return true;
        }
    }

    public IReadOnlyList<PlcHeartbeat> Snapshot()
    {
        lock (_lock) return _heartbeats.Values.OrderBy(h => h.Station, StringComparer.Ordinal).ToList();
    }
}

/// <summary>Lo que trae el latido: <c>{ "station": "plc", "sentAt": "2026-12-11T10:00:10-07:00" }</c>.</summary>
public sealed class PlcHeartbeatRequest
{
    public string? Station { get; set; }

    /// <summary>La hora del PLC. Se valida el formato, pero no se usa: el latido cuenta desde que llega a STR.</summary>
    public DateTimeOffset? SentAt { get; set; }
}

public sealed record PlcHeartbeatParse(string? Station, string? Error);

public static partial class PlcHeartbeatParser
{
    // El nombre de la estación sale en la vista Técnico, en el diagnóstico y en el log: solo letras, números y . _ -,
    // como «plc», «recepcion-1» o «binfiller-3». Termina en \z y no en $: en .NET, $ también acepta un salto de línea
    // al final, y «plc\n» pasaría como otra estación.
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex StationPattern();

    public static PlcHeartbeatParse Parse(string body)
    {
        PlcHeartbeatRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<PlcHeartbeatRequest>(body, PlcJson.Options);
        }
        catch (JsonException ex)
        {
            return new PlcHeartbeatParse(null, $"JSON inválido: {ex.Message}");
        }

        if (request is null) return new PlcHeartbeatParse(null, "Cuerpo vacío.");
        if (string.IsNullOrWhiteSpace(request.Station)) return new PlcHeartbeatParse(null, "Falta station.");
        if (!StationPattern().IsMatch(request.Station))
            return new PlcHeartbeatParse(null,
                "station lleva de 1 a 64 caracteres: letras sin acentos, números, punto, guion o guion bajo.");
        return new PlcHeartbeatParse(request.Station, null);
    }
}
