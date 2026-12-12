using System.Text;
using Microsoft.Extensions.Logging;

namespace Str.Integrations.Plc;

/// <summary>Un request del PLC que STR no aceptó. Station y RequestId van limpios: pueden venir de un request mal formado.</summary>
public sealed record PlcRejection(
    DateTimeOffset At, string Endpoint, int StatusCode, string? Station, string? RequestId, string Reason);

/// <summary>
/// Los últimos requests del PLC que STR rechazó (400 o 409), para verlos en la vista Técnico y en el diagnóstico sin
/// entrar al servidor: cuando el mecatrónico conecte el PLC, lo primero será saber por qué STR no acepta algo. Viven en
/// memoria y empiezan vacíos en cada arranque, como el latido; el log guarda cada uno.
/// </summary>
public sealed class PlcRejections(TimeProvider time, ILogger<PlcRejections>? log = null)
{
    public const int Capacity = 50;
    public const int MaxIdLength = 64;
    public const int MaxReasonLength = 300;

    private readonly Lock _lock = new();
    private readonly LinkedList<PlcRejection> _items = new();

    public PlcRejection Record(string endpoint, int statusCode, string? station, string? requestId, string reason)
    {
        var rejection = new PlcRejection(
            time.GetUtcNow(), endpoint, statusCode, Clean(station, MaxIdLength), Clean(requestId, MaxIdLength),
            Clean(reason, MaxReasonLength) ?? "");
        lock (_lock)
        {
            _items.AddFirst(rejection);
            if (_items.Count > Capacity) _items.RemoveLast();
        }
        log?.LogWarning("Request del PLC rechazado con {StatusCode} en {Endpoint} (estación {Station}, id {RequestId}): {Reason}",
            rejection.StatusCode, rejection.Endpoint, rejection.Station, rejection.RequestId, rejection.Reason);
        return rejection;
    }

    /// <summary>Del más reciente al más viejo.</summary>
    public IReadOnlyList<PlcRejection> Snapshot(int limit = Capacity)
    {
        lock (_lock) return _items.Take(limit).ToList();
    }

    /// <summary>
    /// Sin caracteres de control y con tope de largo: el texto sale en la vista Técnico, en el diagnóstico y en el log,
    /// y un salto de línea en un request mal formado no puede partir una línea del diagnóstico ni del log.
    /// </summary>
    public static string? Clean(string? value, int max)
    {
        if (value is null) return null;
        var text = new StringBuilder(Math.Min(value.Length, max + 1));
        foreach (var c in value)
        {
            if (text.Length == max) return text.Append('…').ToString();
            text.Append(char.IsControl(c) ? '?' : c);
        }
        return text.ToString();
    }
}
