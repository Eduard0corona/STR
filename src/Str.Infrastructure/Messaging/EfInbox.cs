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

    public Task<long?> GetRecoveryStartAsync(string source, string eventType, CancellationToken ct) =>
        db.InboxRecoveryStarts
            .Where(x => x.Source == source && x.EventType == eventType)
            .Select(x => (long?)x.StartSequence)
            .FirstOrDefaultAsync(ct);

    public async Task<bool> TrySetRecoveryStartAsync(string source, string eventType, long start, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO inbox_recovery_starts (source, event_type, start_sequence, recorded_at)
            VALUES ({source}, {eventType}, {start}, {now})
            ON CONFLICT (source, event_type) DO NOTHING", ct);
        return rows == 1;
    }

    public async Task<IReadOnlyList<InboxEntry>> LatestAsync(
        string source, string? eventType, int limit, CancellationToken ct)
    {
        var query = db.Inbox.AsNoTracking().Where(x => x.Source == source);
        if (!string.IsNullOrWhiteSpace(eventType)) query = query.Where(x => x.EventType == eventType);
        var rows = await query.OrderByDescending(x => x.Id).Take(limit).ToListAsync(ct);
        return rows.Select(x => new InboxEntry(
            x.Id, x.EventType, x.SourceSequence, x.ReceivedAt, x.ProcessedAt, x.Attempts, x.LastError, StateOf(x), x.Payload))
            .ToList();
    }

    // El mismo criterio que InboxProcessor: tras MaxAttempts intentos el mensaje ya no se vuelve a tomar.
    private static InboxState StateOf(InboxMessage m) =>
        m.ProcessedAt is not null ? InboxState.Processed
        : m.Attempts >= InboxProcessor.MaxAttempts ? InboxState.Abandoned
        : m.Attempts > 0 ? InboxState.Retrying
        : InboxState.Pending;
}
