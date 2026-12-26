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

    /// <summary>
    /// Cuánto espera la lectura de recepción (contrato v1) a que STR la procese antes de responder 202. Deja margen dentro
    /// de los 5 s que el PLC espera (M5) para la red y para que el PLC lea la respuesta.
    /// </summary>
    public int DecisionWaitMilliseconds { get; set; } = 3000;

    /// <summary>
    /// Las estaciones del PLC que mandan latido, como las acuerda el mecatrónico. Con la lista, STR solo acepta el latido
    /// de esas: el endpoint no pide clave (M15), y sin lista cualquiera en la red podría llenar el tope de
    /// <see cref="PlcConnectionStatus.MaxStations"/> con nombres inventados y dejar fuera a una estación real. Vacía, se
    /// acepta cualquiera hasta el tope, como en desarrollo.
    /// </summary>
    public string[] Stations { get; set; } = [];
}

/// <summary>Los identificadores que manda el PLC en el contrato v1: la estación y el id de cada request.</summary>
public static partial class PlcIds
{
    public const string Rule = "de 1 a 64 caracteres: letras sin acentos, números, punto, guion o guion bajo";

    // Salen en la vista Técnico, en el diagnóstico y en el log, y forman la clave del inbox («v1:estación:id»): sin «:» ni
    // espacios. Termina en \z y no en $: en .NET, $ también acepta un salto de línea al final, y «plc\n» pasaría.
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex Pattern();

    public static bool IsValid(string? value) => value is not null && Pattern().IsMatch(value);

    /// <summary>Null si el valor sirve; si no, por qué no.</summary>
    public static string? Check(string field, string? value) =>
        string.IsNullOrWhiteSpace(value) ? $"Falta {field}."
        : IsValid(value) ? null
        : $"{field} lleva {Rule}.";
}

/// <summary>El último latido que mandó una estación del PLC en esta corrida de STR.</summary>
public sealed record PlcHeartbeat(string Station, DateTimeOffset ReceivedAt);

/// <summary>
/// Cuándo llegó el último latido de cada estación del PLC (contrato v1, ADR 0019). Con él se distingue una línea
/// parada, que sigue mandando latidos, de un PLC que perdió la comunicación con STR. El latido no cambia la
/// trazabilidad y repetirlo no duplica nada, así que no pasa por el inbox: como el callback del Sizer en
/// SizerConnectionStatus, vive en memoria y empieza vacío en cada arranque de STR.
/// </summary>
public sealed class PlcConnectionStatus(TimeProvider time, IReadOnlyCollection<string>? stations = null)
{
    private readonly HashSet<string>? _allowed = stations is { Count: > 0 } ? new(stations, StringComparer.Ordinal) : null;

    /// <summary>Si STR acepta el latido de esta estación: con Plc:Stations, solo de las de la lista.</summary>
    public bool Accepts(string station) => _allowed is null || _allowed.Contains(station);

    /// <summary>
    /// Cuántas estaciones se registran. Las estaciones las acuerda el mecatrónico y son pocas; el tope evita que
    /// cualquiera en la red llene la memoria mandando nombres distintos, porque el endpoint no tiene usuarios (E3).
    /// </summary>
    public const int MaxStations = 32;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, PlcHeartbeat> _heartbeats = new(StringComparer.Ordinal);

    /// <summary>
    /// Registra el latido. Devuelve false si la estación no está en Plc:Stations, o, sin lista, si es nueva y ya se llegó
    /// a <see cref="MaxStations"/>. Con la lista no hace falta el tope: solo entran las que están en ella.
    /// </summary>
    public bool HeartbeatReceived(string station)
    {
        if (!Accepts(station)) return false;
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (_allowed is null && !_heartbeats.ContainsKey(station) && _heartbeats.Count >= MaxStations) return false;
            _heartbeats[station] = new PlcHeartbeat(station, now);
            return true;
        }
    }

    /// <summary>
    /// Deja de vigilar una estación hasta que vuelva a mandar latido. Sin esto, una estación de prueba o una que se retira
    /// deja al PLC en rojo hasta reiniciar STR. Devuelve false si STR no tenía latido de esa estación.
    /// </summary>
    public bool Forget(string station)
    {
        lock (_lock) return _heartbeats.Remove(station);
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

/// <summary>Station va como llegó, también con Error: así el rechazo dice qué estación mandó el latido mal formado.</summary>
public sealed record PlcHeartbeatParse(string? Station, string? Error);

public static class PlcHeartbeatParser
{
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
        return new PlcHeartbeatParse(request.Station, PlcIds.Check("station", request.Station));
    }
}
