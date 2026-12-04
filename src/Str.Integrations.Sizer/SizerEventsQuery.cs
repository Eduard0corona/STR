using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Application.Traceability;

namespace Str.Integrations.Sizer;

/// <summary>Qué hizo STR con un PackComplete.</summary>
public enum PackOutcome
{
    /// <summary>Quedó como pack en STR.</summary>
    Registered,

    /// <summary>Se procesó, pero su salida no está en Traceability:BinOutletIds, así que no se guarda.</summary>
    OutletWithoutBin,

    /// <summary>STR todavía no lo procesa (pendiente, reintentando o abandonado).</summary>
    NotProcessedYet,

    /// <summary>Se procesó y su salida llena bins, pero no hay pack con su BatchGuid y PackId.</summary>
    NotRegistered,
}

public sealed record SizerPackView(
    long PackId, string BatchGuid, int OutletId, string OutletName, string ProductName, int FruitCount, decimal WeightKg,
    IReadOnlyList<PackLotData> Lots, PackOutcome Outcome);

public sealed record SizerBatchView(int? BatchId, string? BatchGuid, string? Stage);

/// <summary>Un evento del Sizer tal como llegó, con su resumen. Pack o Batch son null si el evento no los trae.</summary>
public sealed record SizerEventView(
    long Id, string EventType, long? SizerEventId, string? EventTime, DateTimeOffset ReceivedAt,
    DateTimeOffset? ProcessedAt, int Attempts, string? LastError, InboxState State, SizerPackView? Pack,
    SizerBatchView? Batch, string Payload);

/// <summary>
/// Los últimos eventos del Sizer, para el panel del dashboard. Lee el inbox y la base de STR; nunca llama al Sizer.
/// El pack se lee con <see cref="SizerPacks.ToPackCompleted"/>, igual que cuando STR lo registra.
/// </summary>
public sealed class SizerEventsQuery(IInbox inbox, IStrDbContext db, TraceabilityOptions options)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public async Task<IReadOnlyList<SizerEventView>> LatestAsync(string? eventType, int limit, CancellationToken ct)
    {
        var entries = await inbox.LatestAsync(SizerEventIngestor.Source, eventType, Math.Clamp(limit, 1, MaxLimit), ct);
        var events = entries
            .Select(e => (Entry: e, Event: e.EventType == SizerEventIngestor.UnparsedType ? null : SizerEventParser.ParseSingle(e.Payload)))
            .ToList();
        var packs = events
            .Where(x => x.Event is not null && IsPack(x.Event))
            .ToDictionary(x => x.Entry.Id, x => SizerPacks.ToPackCompleted(x.Event!));
        var registered = await RegisteredAsync(packs.Values, ct);

        return events.Select(x =>
        {
            var pack = packs.GetValueOrDefault(x.Entry.Id);
            return new SizerEventView(
                x.Entry.Id, x.Entry.EventType, x.Entry.Sequence, x.Event?.EventTime, x.Entry.ReceivedAt,
                x.Entry.ProcessedAt, x.Entry.Attempts, x.Entry.LastError, x.Entry.State,
                pack is null ? null : ToView(pack, OutcomeOf(pack, x.Entry, registered)),
                x.Event is null || pack is not null ? null : BatchOf(x.Event),
                x.Entry.Payload);
        }).ToList();
    }

    private async Task<HashSet<(string, long)>> RegisteredAsync(IEnumerable<PackCompleted> packs, CancellationToken ct)
    {
        var list = packs.ToList();
        if (list.Count == 0) return [];
        var guids = list.Select(p => p.BatchGuid).Distinct().ToList();
        var ids = list.Select(p => p.PackId).Distinct().ToList();
        // Por GUID y PackId, para que use el índice único (sizer_batch_guid, sizer_pack_id). El par exacto se compara
        // después: un PackId reiniciado en otro lote no es el mismo pack.
        var found = await db.Packs.AsNoTracking()
            .Where(p => guids.Contains(p.SizerBatchGuid) && ids.Contains(p.SizerPackId))
            .Select(p => new { p.SizerBatchGuid, p.SizerPackId })
            .ToListAsync(ct);
        return found.Select(p => (p.SizerBatchGuid, p.SizerPackId)).ToHashSet();
    }

    // Mismo orden de decisiones que TraceabilityService.OnPackCompleteAsync.
    private PackOutcome OutcomeOf(PackCompleted pack, InboxEntry entry, HashSet<(string, long)> registered)
    {
        if (registered.Contains((pack.BatchGuid, pack.PackId))) return PackOutcome.Registered;
        if (entry.State != InboxState.Processed) return PackOutcome.NotProcessedYet;
        if (options.BinOutletIds.Length > 0 && !options.BinOutletIds.Contains(pack.OutletId))
            return PackOutcome.OutletWithoutBin;
        return PackOutcome.NotRegistered;
    }

    private static SizerPackView ToView(PackCompleted p, PackOutcome outcome) =>
        new(p.PackId, p.BatchGuid, p.OutletId, p.OutletName, p.ProductName, p.FruitCount, p.WeightKg, p.Lots, outcome);

    private static SizerBatchView? BatchOf(SizerEvent e)
    {
        int? batchId = SizerPacks.TryInt(e.Arg("BatchId"), out var id) ? id : null;
        var guid = e.Arg("BatchGuid");
        var stage = e.Arg("Stage");
        return batchId is null && guid is null && stage is null ? null : new SizerBatchView(batchId, guid, stage);
    }

    private static bool IsPack(SizerEvent e) =>
        string.Equals(e.EventName, "PackComplete", StringComparison.OrdinalIgnoreCase);
}
