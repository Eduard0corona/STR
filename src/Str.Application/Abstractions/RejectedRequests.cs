namespace Str.Application.Abstractions;

/// <summary>
/// Un request de una integración que STR no aceptó (un 400 o un 409 del PLC, por ejemplo). Es un registro de lo que
/// pasó, no un evento: no cambia la trazabilidad, y dos rechazos del mismo request son dos ocurrencias que se guardan
/// las dos. Por eso no lleva clave única.
/// </summary>
public sealed record RejectedRequest(
    string Source, DateTimeOffset At, string Endpoint, int StatusCode, string? Station, string? RequestId, string Reason);

/// <summary>
/// Dónde quedan los requests rechazados, para verlos después de reiniciar STR. Guarda solo los más recientes de cada
/// origen: el endpoint no tiene usuarios (E3), y un equipo mal programado no puede llenar la base.
/// </summary>
public interface IRejectedRequestLog
{
    Task RecordAsync(RejectedRequest request, CancellationToken ct);

    /// <summary>Los más recientes de un origen, del más nuevo al más viejo.</summary>
    Task<IReadOnlyList<RejectedRequest>> RecentAsync(string source, int limit, CancellationToken ct);
}
