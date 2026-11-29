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
