namespace Str.Application.Abstractions;

public sealed record OutboxItem(
    long Id, string Destination, string IdempotencyKey, string MessageType, string Payload, DateTimeOffset CreatedAt);

public interface IOutbox
{
    /// <summary>Encola un envío. No guarda: se confirma con IUnitOfWork junto al cambio de dominio.</summary>
    void Enqueue(string destination, string idempotencyKey, string messageType, string payload);
}

/// <summary>Un adaptador por destino (SAP, Oracle, etc.). Debe ser idempotente respecto a IdempotencyKey.</summary>
public interface IErpPublisher
{
    string Destination { get; }
    Task PublishAsync(OutboxItem item, CancellationToken ct);
}
