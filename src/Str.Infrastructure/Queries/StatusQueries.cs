using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Queries;

/// <summary>
/// Lo que llegó de un origen (Sizer o PLC): el último evento y los que siguen sin procesarse. Abandoned cuenta solo los
/// que llegaron dentro de la ventana pedida: hoy un evento abandonado no se puede reprocesar, y uno viejo dejaría al
/// origen en rojo para siempre, tapando cualquier otro diagnóstico.
/// </summary>
public sealed record SourceActivity(string Source, DateTimeOffset? LastReceivedAt, int Pending, int Retrying, int Abandoned);

/// <summary>Los envíos al ERP: cuántos esperan, cuántos están fallando, el último que salió y el último error.</summary>
public sealed record OutboxActivity(int Pending, int Failing, DateTimeOffset? LastSentAt, string? LastError);

/// <summary>Un evento del inbox con al menos un intento fallido que sigue sin procesarse.</summary>
public sealed record FailedInboxMessage(
    long Id, string Source, string EventType, long? Sequence, DateTimeOffset ReceivedAt, int Attempts, string? LastError);

/// <summary>Hasta dónde va la recuperación de un tipo de evento y cuál fue el último que llegó, para compararlos.</summary>
public sealed record RecoveryProgress(string EventType, long Cursor, DateTimeOffset UpdatedAt, long? LastReceived);

/// <summary>
/// Consultas para el estado del dashboard. Solo leen la base de STR: nunca llaman al Sizer ni al PLC. Las tablas de inbox
/// y outbox crecen con cada evento, así que cada consulta usa un índice o solo mira lo que sigue sin procesarse.
/// </summary>
public sealed class StatusQueries(StrDbContext db)
{
    public async Task<SourceActivity> SourceAsync(string source, DateTimeOffset abandonedSince, CancellationToken ct)
    {
        var inbox = db.Inbox.AsNoTracking().Where(m => m.Source == source);
        var last = await inbox.MaxAsync(m => (DateTimeOffset?)m.ReceivedAt, ct);
        var open = inbox.Where(m => m.ProcessedAt == null);
        var pending = await open.CountAsync(ct);
        // El mismo criterio que InboxProcessor: tras MaxAttempts intentos el evento ya no se vuelve a tomar.
        var retrying = await open.CountAsync(m => m.Attempts > 0 && m.Attempts < InboxProcessor.MaxAttempts, ct);
        var abandoned = await open.CountAsync(
            m => m.Attempts >= InboxProcessor.MaxAttempts && m.ReceivedAt >= abandonedSince, ct);
        return new SourceActivity(source, last, pending, retrying, abandoned);
    }

    public async Task<OutboxActivity> OutboxAsync(CancellationToken ct)
    {
        var outbox = db.Outbox.AsNoTracking();
        var open = outbox.Where(m => m.ProcessedAt == null);
        var pending = await open.CountAsync(ct);
        var failing = await open.CountAsync(m => m.Attempts > 0, ct);
        var lastSent = await outbox.MaxAsync(m => m.ProcessedAt, ct);
        var lastError = failing == 0 ? null : await open
            .Where(m => m.LastError != null)
            .OrderByDescending(m => m.Id)
            .Select(m => m.LastError)
            .FirstOrDefaultAsync(ct);
        return new OutboxActivity(pending, failing, lastSent, lastError);
    }

    /// <summary>Los eventos sin procesar con al menos un intento fallido, del más reciente al más viejo.</summary>
    public async Task<IReadOnlyList<FailedInboxMessage>> FailedAsync(int limit, CancellationToken ct) =>
        await db.Inbox.AsNoTracking()
            .Where(m => m.ProcessedAt == null && m.Attempts > 0)
            .OrderByDescending(m => m.Id)
            .Take(limit)
            .Select(m => new FailedInboxMessage(
                m.Id, m.Source, m.EventType, m.SourceSequence, m.ReceivedAt, m.Attempts, m.LastError))
            .ToListAsync(ct);

    /// <summary>El cursor de la recuperación de cada tipo de evento de un origen, con el último consecutivo recibido.</summary>
    public async Task<IReadOnlyList<RecoveryProgress>> RecoveryAsync(string source, CancellationToken ct)
    {
        var cursors = await db.InboxRecoveryCursors.AsNoTracking()
            .Where(c => c.Source == source)
            .OrderBy(c => c.EventType)
            .ToListAsync(ct);
        var progress = new List<RecoveryProgress>(cursors.Count);
        foreach (var c in cursors)
        {
            // El último recibido es el de mayor id del inbox, igual que en la recuperación: no el mayor consecutivo.
            var last = await db.Inbox.AsNoTracking()
                .Where(m => m.Source == source && m.EventType == c.EventType && m.SourceSequence != null)
                .OrderByDescending(m => m.Id)
                .Select(m => m.SourceSequence)
                .FirstOrDefaultAsync(ct);
            progress.Add(new RecoveryProgress(c.EventType, c.LastSequence, c.UpdatedAt, last));
        }
        return progress;
    }

    /// <summary>Los huecos en que STR no estuvo corriendo desde <paramref name="since"/>, del más nuevo al más viejo.</summary>
    public async Task<IReadOnlyList<Downtime>> DowntimeAsync(DateTimeOffset since, DateTimeOffset now, CancellationToken ct) =>
        (await ServiceRunGaps.OverlappingAsync(db, since, now, ct)).OrderByDescending(g => g.From).ToList();
}
