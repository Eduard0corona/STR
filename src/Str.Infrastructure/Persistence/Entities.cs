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
/// Desde qué consecutivo recupera STR un origen y tipo de evento mientras todavía no ha recibido ninguno. Se guarda una
/// sola vez, en la primera suscripción: si el callback nunca llega, la recuperación trae lo que pasó desde entonces, sin
/// el historial anterior del origen. Una fila por origen y tipo: la llave es la pareja y solo cuenta la primera.
/// </summary>
public sealed class InboxRecoveryStart
{
    public string Source { get; set; } = "";
    public string EventType { get; set; } = "";
    public long StartSequence { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}
