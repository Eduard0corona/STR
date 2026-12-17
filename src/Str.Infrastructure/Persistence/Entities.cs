namespace Str.Infrastructure.Persistence;

public sealed class InboxMessage
{
    public long Id { get; set; }
    public string Source { get; set; } = "";
    public string MessageKey { get; set; } = "";
    public string EventType { get; set; } = "";
    public string Payload { get; set; } = "";
    public long? SourceSequence { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

public sealed class OutboxMessage
{
    public long Id { get; set; }
    public string Destination { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public string MessageType { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// Una corrida de STR, de que arranca a que se detiene. Entre una y la siguiente STR no estuvo corriendo: lo que mandó
/// el PLC en ese hueco pudo no llegar (pregunta M4). El Id lo genera cada proceso al arrancar, así que no se repite.
/// </summary>
public sealed class ServiceRun
{
    public Guid Id { get; set; }
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>Se actualiza cada minuto: si STR se cae sin detenerse, es lo último que se sabe de esa corrida.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>Null mientras corre, o si se cayó sin detenerse.</summary>
    public DateTimeOffset? StoppedAt { get; set; }

    public string Version { get; set; } = "";
}

/// <summary>
/// Un request de una integración que STR rechazó (<see cref="Application.Abstractions.RejectedRequest"/>). El Id da el
/// orden de llegada y sirve para dejar solo los más recientes de cada origen.
/// </summary>
public sealed class RejectedRequestRecord
{
    public long Id { get; set; }
    public string Source { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string Endpoint { get; set; } = "";
    public int StatusCode { get; set; }
    public string? Station { get; set; }
    public string? RequestId { get; set; }
    public string Reason { get; set; } = "";
}

/// <summary>
/// Hasta dónde llegó la recuperación de un origen y tipo de evento: todo lo que hay hasta LastSequence ya está en el
/// inbox, o pasó antes de que STR se suscribiera. Avanza con lo que trae la recuperación y con lo que el callback
/// entregó sin huecos. InboxWatermark es el mayor id del inbox al crearlo o tras un reinicio de la numeración: solo lo
/// que entró después cuenta como entregado, porque lo anterior puede ser de otra numeración. Una fila por origen y tipo.
/// </summary>
public sealed class InboxRecoveryCursor
{
    public string Source { get; set; } = "";
    public string EventType { get; set; } = "";
    public long LastSequence { get; set; }
    public long InboxWatermark { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
