using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Messaging;

public sealed class EfInbox(StrDbContext db) : IInbox
{
    public async Task<bool> TryAddAsync(
        string source, string messageKey, string eventType, string payload, long? sequence, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO inbox_messages (source, message_key, event_type, payload, source_sequence, received_at, attempts)
            VALUES ({source}, {messageKey}, {eventType}, {payload}, {sequence}, {now}, 0)
            ON CONFLICT (source, message_key) DO NOTHING", ct);
        return rows == 1;
    }

    // El id del inbox crece con cada mensaje que entra, así que el de mayor id es el último recibido.
    public Task<long?> GetLastSequenceAsync(string source, string eventType, CancellationToken ct) =>
        db.Inbox
            .Where(x => x.Source == source && x.EventType == eventType && x.SourceSequence != null)
            .OrderByDescending(x => x.Id)
            .Select(x => x.SourceSequence)
            .FirstOrDefaultAsync(ct);
}
