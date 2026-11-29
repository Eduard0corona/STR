using Str.Application.Abstractions;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Messaging;

public sealed class EfOutbox(StrDbContext db) : IOutbox
{
    public void Enqueue(string destination, string idempotencyKey, string messageType, string payload)
    {
        var now = DateTimeOffset.UtcNow;
        db.Outbox.Add(new OutboxMessage
        {
            Destination = destination,
            IdempotencyKey = idempotencyKey,
            MessageType = messageType,
            Payload = payload,
            CreatedAt = now,
            NextAttemptAt = now,
        });
    }
}
