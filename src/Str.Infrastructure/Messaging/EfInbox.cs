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

    public Task<RecoveryCursor?> GetRecoveryCursorAsync(string source, string eventType, CancellationToken ct) =>
        db.InboxRecoveryCursors.AsNoTracking()
            .Where(x => x.Source == source && x.EventType == eventType)
            .Select(x => new RecoveryCursor(x.LastSequence, x.InboxWatermark))
            .FirstOrDefaultAsync(ct);

    public async Task<bool> TryStartRecoveryCursorAsync(
        string source, string eventType, long lastSequence, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO inbox_recovery_cursors (source, event_type, last_sequence, inbox_watermark, updated_at)
            SELECT {source}, {eventType}, {lastSequence}, COALESCE(MAX(id), 0), {now} FROM inbox_messages
            ON CONFLICT (source, event_type) DO NOTHING", ct);
        return rows == 1;
    }

    public async Task SaveRecoveryCursorAsync(
        string source, string eventType, long lastSequence, bool moveWatermark, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO inbox_recovery_cursors (source, event_type, last_sequence, inbox_watermark, updated_at)
            SELECT {source}, {eventType}, {lastSequence}, COALESCE(MAX(id), 0), {now} FROM inbox_messages
            ON CONFLICT (source, event_type) DO UPDATE SET
                last_sequence = EXCLUDED.last_sequence,
                inbox_watermark = CASE WHEN {moveWatermark}
                    THEN EXCLUDED.inbox_watermark ELSE inbox_recovery_cursors.inbox_watermark END,
                updated_at = EXCLUDED.updated_at", ct);
    }

    public async Task<IReadOnlyList<long>> SequencesReceivedAfterAsync(
        string source, string eventType, long inboxWatermark, long afterSequence, int limit, CancellationToken ct) =>
        await db.Inbox.AsNoTracking()
            .Where(x => x.Source == source && x.EventType == eventType && x.Id > inboxWatermark
                && x.SourceSequence > afterSequence)
            .OrderBy(x => x.SourceSequence)
            .Select(x => x.SourceSequence!.Value)
            .Take(limit)
            .ToListAsync(ct);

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

    public async Task<InboxEntry?> FindAsync(string source, string messageKey, CancellationToken ct)
    {
        var x = await db.Inbox.AsNoTracking().FirstOrDefaultAsync(m => m.Source == source && m.MessageKey == messageKey, ct);
        return x is null ? null : new InboxEntry(
            x.Id, x.EventType, x.SourceSequence, x.ReceivedAt, x.ProcessedAt, x.Attempts, x.LastError, StateOf(x), x.Payload);
    }

    // El mismo criterio que InboxProcessor: tras MaxAttempts intentos el mensaje ya no se vuelve a tomar.
    private static InboxState StateOf(InboxMessage m) =>
        m.ProcessedAt is not null ? InboxState.Processed
        : m.Attempts >= InboxProcessor.MaxAttempts ? InboxState.Abandoned
        : m.Attempts > 0 ? InboxState.Retrying
        : InboxState.Pending;
}
