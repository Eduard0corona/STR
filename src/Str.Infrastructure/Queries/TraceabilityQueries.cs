using Microsoft.EntityFrameworkCore;
using Str.Application.Traceability;
using Str.Domain.Traceability;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Queries;

/// <summary>Dónde está el envío al ERP de un bin de salida.</summary>
public enum ErpState { NoPack, NoWeight, NotQueued, Queued, Sent }

public sealed record ErpStatus(ErpState State, int Attempts, DateTimeOffset? SentAt, string? LastError);

/// <summary>Un bin de entrada. RequestId es el id que el PLC le dio a la lectura (contrato v1); null con el provisional.</summary>
public sealed record InboundBinRow(
    long Id, string Station, string? RequestId, InboundBinStatus Status, decimal? NetWeightKg, DateTimeOffset ReadAt);

/// <summary>
/// Las lecturas de entrada con el código de un lote. Count y Bins son todas, también las que están en revisión o
/// rechazadas; EnteredCount y NetWeightKg, solo las que entraron a la línea (<see cref="InboundBin.EnteredTheLine"/>):
/// con el contrato v1 un bin rechazado o en revisión también guarda su peso, y no es fruta del lote.
/// </summary>
public sealed record InboundSummary(
    int Count, int EnteredCount, decimal NetWeightKg, DateTimeOffset? FirstReadAt, DateTimeOffset? LastReadAt,
    IReadOnlyList<InboundBinRow> Bins);

public sealed record PackInfo(
    long Id, long SizerPackId, int OutletId, string OutletName, string ProductName, int FruitCount, decimal SizerWeightKg,
    DateTimeOffset ReceivedAt);

/// <summary>
/// Lo que un lote aportó a un pack, uno por lote: si varias partes del pack son del mismo lote, van sumadas.
/// LotId es null si el lote no está registrado en STR.
/// </summary>
public sealed record LotShare(
    string LotCode, long? LotId, LotStatus? LotStatus, int FruitCount, decimal WeightKg, InboundSummary Inbound);

public sealed record OutboundBinTrace(
    long Id, string BinCode, int OutletId, decimal? NetWeightKg, DateTimeOffset ReadAt, ErpStatus Erp, PackInfo? Pack,
    IReadOnlyList<LotShare> Lots);

public sealed record LotInfo(
    long Id, string Code, LotStatus Status, int? SizerBatchId, DateTimeOffset CreatedAt, DateTimeOffset? ActivatedAt,
    DateTimeOffset? ClosedAt);

public sealed record OutboundBinRow(long Id, string BinCode, decimal? NetWeightKg, DateTimeOffset ReadAt, ErpStatus Erp);

public sealed record LotPack(PackInfo Pack, int FruitCountFromLot, decimal WeightKgFromLot, OutboundBinRow? OutboundBin);

public sealed record LotTotals(decimal InboundKg, decimal PackedKg, int OutboundBins, int SentToErp);

/// <summary>
/// Lot es null si el código no está registrado en STR pero aparece en lecturas o en packs del Sizer. Downtime son los
/// huecos en que STR no estuvo corriendo mientras el lote estaba en la línea: lo que mandó el PLC en ellos pudo no
/// llegar, según lo que haga el PLC cuando STR no responde (pregunta M4).
/// </summary>
public sealed record LotTrace(
    string Code, LotInfo? Lot, InboundSummary Inbound, IReadOnlyList<LotPack> Packs, LotTotals Totals,
    IReadOnlyList<Downtime> Downtime);

/// <summary>
/// Un lote que tuvo actividad en el día. Los totales son de todo el lote, no del día: su fruta puede entrar un día y
/// empacarse al siguiente, y comparar lo empacado con lo que entró solo dice algo sobre el lote completo.
/// </summary>
public sealed record DayLot(string Code, LotStatus? Status, LotTotals Totals);

/// <summary>
/// Lo que pasó en un día, para los dueños (ADR 0030). Los kilos que entraron son de los bins que entraron a la línea;
/// InboundWithoutWeight son los que no suman porque no tienen peso. LotCount puede ser mayor que los lotes de Lots.
/// </summary>
public sealed record DaySummary(
    int InboundBins, decimal InboundKg, int InboundWithoutWeight, int Packs, decimal PackedKg, int OutboundBins,
    int SentToErp, int LotCount, IReadOnlyList<DayLot> Lots, IReadOnlyList<Downtime> Downtime);

/// <summary>Un bin de salida reciente, con dónde va su envío al ERP.</summary>
public sealed record RecentOutboundBin(
    long Id, string BinCode, int OutletId, decimal? NetWeightKg, DateTimeOffset ReadAt, long? PackId, ErpStatus Erp);

/// <summary>
/// Una lectura de entrada que espera que el operador la libere o la rechace. Con el RequestId del PLC, el operador y el
/// mecatrónico hablan del mismo bin que el PLC tiene detenido. LotStatus es cómo está su lote ahora (null, sin registrar):
/// el motivo se guardó al leerlo, y si alguien lo registró después, el bin ya se puede liberar.
/// </summary>
public sealed record PendingReviewBin(
    long Id, string Station, string? RequestId, string LotCode, InboundBinStatus Status, string? ReviewReason,
    decimal? NetWeightKg, DateTimeOffset ReadAt, LotStatus? LotStatus);

public sealed record PendingReview(int Total, IReadOnlyList<PendingReviewBin> Bins);

public sealed record UnlinkedWeightView(
    long Id, string Station, decimal NetWeightKg, DateTimeOffset WeighedAt, string? ReadRequestId, string Reason);

/// <summary>Los pesos que no quedaron en ningún bin y siguen sin ligarse: el total y los más recientes.</summary>
public sealed record UnlinkedWeights(int Total, IReadOnlyList<UnlinkedWeightView> Weights);

public sealed record WaitingDecisionView(
    long Id, string Station, string ReadRequestId, bool Released, string? Operator, DateTimeOffset DecidedAt);

/// <summary>Las decisiones del botón del panel que esperan su lectura: el total y las más recientes (ADR 0023).</summary>
public sealed record WaitingDecisions(int Total, IReadOnlyList<WaitingDecisionView> Decisions);

public sealed record CsvReadView(
    long Id, string Station, string? RequestId, string LotCode, string? Reason, decimal? NetWeightKg, DateTimeOffset ReadAt);

/// <summary>
/// Las lecturas que el PLC reenvió desde su CSV y que el operador había dejado pasar a mano con STR caído: el total, cuántas
/// en los últimos 30 días y las más recientes (ADR 0023). Sirve para ver si pasa seguido o muy de vez en cuando.
/// </summary>
public sealed record CsvReads(int Total, int Last30Days, IReadOnlyList<CsvReadView> Reads);

/// <summary>Una decisión del panel que STR no aplicó tal como llegó, con el motivo.</summary>
public sealed record NotedDecisionView(
    long Id, string Station, string ReadRequestId, bool Released, string? Operator, DateTimeOffset DecidedAt,
    ReceptionDecisionOutcome Outcome, string Note);

/// <summary>
/// Consultas de trazabilidad, de solo lectura. Un pack se atribuye a un lote con la misma regla que el envío al ERP
/// (TraceabilityService.QueueErpAsync): primero por el id del lote en el Sizer y, si STR no lo conoce, por el nombre
/// del lote en el Sizer. Así lo que muestra la consulta coincide con lo que se mandó.
/// La fruta se mezcla en la línea: de un bin de salida se sabe de qué lotes vino, no de qué bins de entrada exactos.
/// </summary>
public sealed class TraceabilityQueries(StrDbContext db)
{
    /// <summary>Todos los bins de salida con ese código, del más reciente al más viejo (un código podría reutilizarse, E6).</summary>
    public async Task<IReadOnlyList<OutboundBinTrace>> OutboundBinAsync(string binCode, CancellationToken ct)
    {
        var code = binCode.Trim();
        var bins = await db.OutboundBins.AsNoTracking()
            .Include(b => b.Pack!).ThenInclude(p => p.Lots)
            .Where(b => b.BinCode == code)
            .OrderByDescending(b => b.Id)
            .ToListAsync(ct);
        if (bins.Count == 0) return [];

        var erp = await ErpStatusesAsync(bins, ct);
        var owners = await OwnersAsync(bins.Where(b => b.Pack != null).SelectMany(b => b.Pack!.Lots).ToList(), ct);
        var inbound = new Dictionary<string, InboundSummary>();

        var result = new List<OutboundBinTrace>();
        foreach (var bin in bins)
        {
            // Dos partes del pack pueden caer en el mismo lote (dos lotes del Sizer con el mismo nombre, o un lote
            // reabierto con otro id): se suman, para que el lote salga una vez con su total.
            var parts = (bin.Pack?.Lots.AsEnumerable() ?? [])
                .GroupBy(pl => owners[pl.Id]?.Code ?? pl.BatchName)
                .Select(g => (Code: g.Key, Lot: owners[g.First().Id], Fruit: g.Sum(p => p.FruitCount), Kg: g.Sum(p => p.WeightKg)))
                .OrderByDescending(x => x.Kg);
            var lots = new List<LotShare>();
            foreach (var part in parts)
            {
                if (!inbound.TryGetValue(part.Code, out var summary))
                    inbound[part.Code] = summary = await InboundAsync(part.Lot?.Id, part.Code, ct);
                lots.Add(new LotShare(part.Code, part.Lot?.Id, part.Lot?.Status, part.Fruit, part.Kg, summary));
            }
            result.Add(new OutboundBinTrace(
                bin.Id, bin.BinCode, bin.OutletId, bin.NetWeightKg, bin.ReadAt, erp[bin.Id],
                bin.Pack is null ? null : ToInfo(bin.Pack), lots));
        }
        return result;
    }

    /// <summary>El lote con sus bins de entrada, los packs donde aparece y adónde fue su fruta. Null si no hay nada.</summary>
    public Task<LotTrace?> LotAsync(string code, CancellationToken ct) => LotAsync(code.Trim(), erpDestination: null, ct);

    // code, tal cual: el Sizer puede mandar un nombre con espacios, y recortado no se encontrarían sus packs.
    // erpDestination: null, los envíos a cualquier destino; si no, solo los de ese (ver ErpStatusesAsync).
    private async Task<LotTrace?> LotAsync(string code, string? erpDestination, CancellationToken ct)
    {
        var lot = await db.Lots.AsNoTracking().FirstOrDefaultAsync(l => l.Code == code, ct);
        var batchId = lot?.SizerBatchId;

        var packs = await db.Packs.AsNoTracking()
            .Include(p => p.Lots)
            .Include(p => p.OutboundBin)
            .Where(p => p.Lots.Any(l => l.BatchName == code || (batchId != null && l.SizerBatchId == batchId)))
            .OrderBy(p => p.Id)
            .ToListAsync(ct);
        var owners = await OwnersAsync(packs.SelectMany(p => p.Lots).ToList(), ct);

        // Solo las partes del pack que la regla del ERP atribuye a este lote.
        bool Mine(PackLot pl) => lot is not null ? owners[pl.Id]?.Id == lot.Id : owners[pl.Id] is null && pl.BatchName == code;
        var mine = packs
            .Select(p => (Pack: p, Parts: p.Lots.Where(Mine).ToList()))
            .Where(x => x.Parts.Count > 0)
            .ToList();

        var inbound = await InboundAsync(lot?.Id, code, ct);
        if (lot is null && mine.Count == 0 && inbound.Count == 0) return null;

        var bins = mine.Where(x => x.Pack.OutboundBin != null).Select(x => x.Pack.OutboundBin!).ToList();
        var erp = await ErpStatusesAsync(bins, ct, erpDestination);

        var lotPacks = mine.Select(x =>
        {
            var b = x.Pack.OutboundBin;
            return new LotPack(
                ToInfo(x.Pack), x.Parts.Sum(p => p.FruitCount), x.Parts.Sum(p => p.WeightKg),
                b is null ? null : new OutboundBinRow(b.Id, b.BinCode, b.NetWeightKg, b.ReadAt, erp[b.Id]));
        }).ToList();

        var totals = new LotTotals(
            inbound.NetWeightKg,
            lotPacks.Sum(p => p.WeightKgFromLot),
            bins.Count,
            bins.Count(b => erp[b.Id].State == ErpState.Sent));

        var info = lot is null ? null
            : new LotInfo(lot.Id, lot.Code, lot.Status, lot.SizerBatchId, lot.CreatedAt, lot.ActivatedAt, lot.ClosedAt);

        // El lote estuvo en la línea desde que se registró o se leyó por primera vez. Si sigue abierto, hasta ahora. Si se
        // cerró, hasta su cierre o hasta lo último que se vio de él, lo que sea después: su fruta se sigue empacando un
        // rato después del BatchChange que lo cierra. Si STR no lo conoce, hasta lo último que se vio.
        var activity = new[] { lot?.CreatedAt, inbound.FirstReadAt, mine.Count == 0 ? null : mine.Min(x => x.Pack.ReceivedAt) }
            .Where(d => d is not null).Select(d => d!.Value).ToList();
        var lastSeen = new[]
            {
                inbound.LastReadAt,
                mine.Count == 0 ? null : mine.Max(x => x.Pack.ReceivedAt),
                bins.Count == 0 ? null : bins.Max(b => b.ReadAt),
            }
            .Where(d => d is not null).Select(d => d!.Value).DefaultIfEmpty(activity.Min()).Max();
        var to = lot is null ? lastSeen
            : lot.ClosedAt is { } closed ? (closed > lastSeen ? closed : lastSeen)
            : DateTimeOffset.MaxValue;
        var downtime = await ServiceRunGaps.OverlappingAsync(db, activity.Min(), to, ct);

        return new LotTrace(code, info, inbound, lotPacks, totals, downtime);
    }

    /// <summary>
    /// El resumen de un periodo [from, to), que quien llama hace de un día. Los lotes van con los activos primero y luego
    /// los que tuvieron actividad más reciente. Sus totales salen de LotAsync: son los de Trazabilidad.
    /// </summary>
    /// <param name="erpDestination">
    /// El destino configurado hoy. Solo cuentan los envíos a él: al conectar el ERP, los bins que antes solo se escribieron
    /// en el log no están en el ERP, aunque su mensaje del outbox esté procesado.
    /// </param>
    public async Task<DaySummary> DayAsync(
        DateTimeOffset from, DateTimeOffset to, int maxLots, string erpDestination, CancellationToken ct)
    {
        // timestamptz solo acepta UTC.
        (from, to) = (from.ToUniversalTime(), to.ToUniversalTime());

        var read = await db.InboundBins.AsNoTracking()
            .Where(b => b.ReadAt >= from && b.ReadAt < to)
            .Select(b => new { Code = b.Lot != null ? b.Lot.Code : b.LotCode, b.Status, b.NetWeightKg, b.ReadAt })
            .ToListAsync(ct);
        var entered = read.Where(b => InboundBin.EnteredTheLine(b.Status)).ToList();

        var packs = await db.Packs.AsNoTracking()
            .Include(p => p.Lots)
            .Where(p => p.ReceivedAt >= from && p.ReceivedAt < to)
            .ToListAsync(ct);
        var owners = await OwnersAsync(packs.SelectMany(p => p.Lots).ToList(), ct);

        var outbound = await db.OutboundBins.AsNoTracking()
            .Where(b => b.ReadAt >= from && b.ReadAt < to)
            .ToListAsync(ct);
        var erp = await ErpStatusesAsync(outbound, ct, erpDestination);

        // Una lectura «No read» que llegó del CSV entró sin código: cuenta en los kilos del día, pero no es de ningún lote.
        var codes = entered.Select(b => (b.Code, At: b.ReadAt))
            .Concat(packs.SelectMany(p => p.Lots.Select(l => (Code: owners[l.Id]?.Code ?? l.BatchName, At: p.ReceivedAt))))
            .Where(x => !string.IsNullOrWhiteSpace(x.Code))
            .GroupBy(x => x.Code)
            .Select(g => (Code: g.Key, LastAt: g.Max(x => x.At)))
            .ToList();
        var active = (await ActiveLotsAsync(ct)).Select(l => l.Code).ToHashSet();
        var lots = new List<DayLot>();
        foreach (var (code, _) in codes.OrderByDescending(c => active.Contains(c.Code)).ThenByDescending(c => c.LastAt).Take(maxLots))
            if (await LotAsync(code, erpDestination, ct) is { } lot)
                lots.Add(new DayLot(lot.Code, lot.Lot?.Status, lot.Totals));

        return new DaySummary(
            entered.Count, entered.Sum(b => b.NetWeightKg ?? 0m), entered.Count(b => b.NetWeightKg is null),
            packs.Count, packs.Sum(p => p.SizerWeightKg),
            outbound.Count, outbound.Count(b => erp[b.Id].State == ErpState.Sent),
            codes.Count, lots, await ServiceRunGaps.OverlappingAsync(db, from, to, ct));
    }

    // Misma regla que el envío al ERP: id del lote en el Sizer, y si STR no lo conoce, el nombre.
    private async Task<Dictionary<long, Lot?>> OwnersAsync(IReadOnlyCollection<PackLot> parts, CancellationToken ct)
    {
        if (parts.Count == 0) return new();
        var ids = parts.Select(p => p.SizerBatchId).Distinct().ToList();
        var names = parts.Select(p => p.BatchName).Distinct().ToList();
        var lots = await db.Lots.AsNoTracking()
            .Where(l => (l.SizerBatchId != null && ids.Contains(l.SizerBatchId.Value)) || names.Contains(l.Code))
            .ToListAsync(ct);
        return parts.ToDictionary(
            p => p.Id,
            p => lots.FirstOrDefault(l => l.SizerBatchId == p.SizerBatchId) ?? lots.FirstOrDefault(l => l.Code == p.BatchName));
    }

    // Las lecturas validadas o liberadas llevan el lote; las que están en revisión o rechazadas, solo el código leído.
    private async Task<InboundSummary> InboundAsync(long? lotId, string code, CancellationToken ct)
    {
        var rows = await db.InboundBins.AsNoTracking()
            .Where(b => (lotId != null && b.LotId == lotId) || (b.LotId == null && b.LotCode == code))
            .OrderBy(b => b.Id)
            .Select(b => new InboundBinRow(b.Id, b.Station, b.RequestId, b.Status, b.NetWeightKg, b.ReadAt))
            .ToListAsync(ct);
        var entered = rows.Where(b => InboundBin.EnteredTheLine(b.Status)).ToList();
        return new InboundSummary(
            rows.Count,
            entered.Count,
            entered.Sum(b => b.NetWeightKg ?? 0m),
            rows.Count == 0 ? null : rows.Min(b => b.ReadAt),
            rows.Count == 0 ? null : rows.Max(b => b.ReadAt),
            rows);
    }

    /// <summary>
    /// Los bins de salida más recientes con el estado de su envío al ERP, el mismo que da la consulta por bin: así el
    /// dashboard no dice «en cola» de un bin que ya se envió.
    /// </summary>
    public async Task<IReadOnlyList<RecentOutboundBin>> RecentOutboundBinsAsync(int count, CancellationToken ct)
    {
        var bins = await db.OutboundBins.AsNoTracking()
            .OrderByDescending(b => b.Id)
            .Take(count)
            .ToListAsync(ct);
        var erp = await ErpStatusesAsync(bins, ct);
        return bins
            .Select(b => new RecentOutboundBin(b.Id, b.BinCode, b.OutletId, b.NetWeightKg, b.ReadAt, b.PackId, erp[b.Id]))
            .ToList();
    }

    /// <summary>
    /// Todos los lotes activos, del activado primero al último. Puede haber varios a la vez, y el que corre puede ser
    /// más viejo que los lotes recientes: si solo se buscara entre esos, el dashboard diría que no hay lote activo.
    /// </summary>
    public async Task<IReadOnlyList<LotInfo>> ActiveLotsAsync(CancellationToken ct) =>
        await db.Lots.AsNoTracking()
            .Where(l => l.Status == LotStatus.Active)
            .OrderBy(l => l.ActivatedAt).ThenBy(l => l.Id)
            .Select(l => new LotInfo(l.Id, l.Code, l.Status, l.SizerBatchId, l.CreatedAt, l.ActivatedAt, l.ClosedAt))
            .ToListAsync(ct);

    /// <summary>
    /// Las lecturas en revisión, de la más vieja a la más nueva, sin importar cuántas lecturas llegaron después: si solo
    /// se vieran entre las recientes, una lectura en revisión desaparecería de la pantalla donde se libera.
    /// </summary>
    public async Task<PendingReview> PendingReviewAsync(int limit, CancellationToken ct)
    {
        var pending = db.InboundBins.AsNoTracking().Where(b => b.Status == InboundBinStatus.PendingReview);
        var total = await pending.CountAsync(ct);
        var bins = await pending
            .OrderBy(b => b.Id)
            .Take(limit)
            .Select(b => new PendingReviewBin(
                b.Id, b.Station, b.RequestId, b.LotCode, b.Status, b.ReviewReason, b.NetWeightKg, b.ReadAt,
                db.Lots.Where(l => l.Code == b.LotCode).Select(l => (LotStatus?)l.Status).FirstOrDefault()))
            .ToListAsync(ct);
        return new PendingReview(total, bins);
    }

    /// <summary>
    /// Los pesos sin lectura que siguen sin ligarse, del más reciente al más viejo. Antes se descartaban sin dejar rastro;
    /// los que se ligaron cuando llegó su lectura ya no se muestran.
    /// </summary>
    public async Task<UnlinkedWeights> UnlinkedWeightsAsync(int limit, CancellationToken ct)
    {
        var open = db.UnlinkedWeights.AsNoTracking().Where(w => w.LinkedAt == null);
        var total = await open.CountAsync(ct);
        var weights = await open
            .OrderByDescending(w => w.Id)
            .Take(limit)
            .Select(w => new UnlinkedWeightView(w.Id, w.Station, w.NetWeightKg, w.WeighedAt, w.ReadRequestId, w.Reason))
            .ToListAsync(ct);
        return new UnlinkedWeights(total, weights);
    }

    /// <summary>
    /// Las decisiones del panel que llegaron antes que su lectura y la siguen esperando, de la más reciente a la más vieja.
    /// Normalmente la lectura llega en seguida con el reenvío del CSV; una que se queda aquí es una lectura que no llegó.
    /// </summary>
    public async Task<WaitingDecisions> WaitingDecisionsAsync(int limit, CancellationToken ct)
    {
        var waiting = db.ReceptionDecisions.AsNoTracking()
            .Where(d => d.Outcome == ReceptionDecisionOutcome.WaitingForRead);
        var total = await waiting.CountAsync(ct);
        var decisions = await waiting
            .OrderByDescending(d => d.Id)
            .Take(limit)
            .Select(d => new WaitingDecisionView(d.Id, d.Station, d.ReadRequestId, d.Released, d.Operator, d.DecidedAt))
            .ToListAsync(ct);
        return new WaitingDecisions(total, decisions);
    }

    public async Task<CsvReads> CsvReadsAsync(int limit, DateTimeOffset now, CancellationToken ct)
    {
        var fromCsv = db.InboundBins.AsNoTracking().Where(b => b.Status == InboundBinStatus.ReleasedFromCsv);
        var total = await fromCsv.CountAsync(ct);
        var since = now.AddDays(-30);
        var recent = await fromCsv.CountAsync(b => b.ReadAt >= since, ct);
        var reads = await fromCsv
            .OrderByDescending(b => b.Id)
            .Take(limit)
            .Select(b => new CsvReadView(b.Id, b.Station, b.RequestId, b.LotCode, b.ReviewReason, b.NetWeightKg, b.ReadAt))
            .ToListAsync(ct);
        return new CsvReads(total, recent, reads);
    }

    /// <summary>
    /// Las decisiones del panel más recientes que llevan motivo: un bin liberado sin lote registrado, que hay que sacar de
    /// la línea, o una decisión que STR ignoró. El aviso de SignalR se pierde al recargar o con el siguiente aviso; esto
    /// queda en la base.
    /// </summary>
    public async Task<IReadOnlyList<NotedDecisionView>> NotedDecisionsAsync(int limit, CancellationToken ct) =>
        await db.ReceptionDecisions.AsNoTracking()
            .Where(d => d.Note != null)
            .OrderByDescending(d => d.Id)
            .Take(limit)
            .Select(d => new NotedDecisionView(
                d.Id, d.Station, d.ReadRequestId, d.Released, d.Operator, d.DecidedAt, d.Outcome, d.Note!))
            .ToListAsync(ct);

    // Con destination, solo cuentan los envíos a ese destino; sin él, los de todos.
    private async Task<Dictionary<long, ErpStatus>> ErpStatusesAsync(
        IReadOnlyCollection<OutboundBin> bins, CancellationToken ct, string? destination = null)
    {
        var keys = bins.Select(b => ErpMessages.KeyFor(b.PublicId)).ToList();
        List<OutboxMessage> messages = keys.Count == 0 ? []
            : await db.Outbox.AsNoTracking()
                .Where(m => keys.Contains(m.IdempotencyKey) && (destination == null || m.Destination == destination))
                .ToListAsync(ct);

        return bins.ToDictionary(b => b.Id, b =>
        {
            if (b.PackId is null) return new ErpStatus(ErpState.NoPack, 0, null, null);
            if (b.NetWeightKg is null) return new ErpStatus(ErpState.NoWeight, 0, null, null);
            var key = ErpMessages.KeyFor(b.PublicId);
            // Un envío por destino: cuenta como enviado cuando todos llegaron.
            var sent = messages.Where(m => m.IdempotencyKey == key).ToList();
            if (sent.Count == 0) return new ErpStatus(ErpState.NotQueued, 0, null, null);
            var pending = sent.Where(m => m.ProcessedAt is null).ToList();
            return pending.Count == 0
                ? new ErpStatus(ErpState.Sent, sent.Max(m => m.Attempts), sent.Max(m => m.ProcessedAt), null)
                : new ErpStatus(ErpState.Queued, pending.Max(m => m.Attempts), null,
                    pending.Select(m => m.LastError).FirstOrDefault(e => e != null));
        });
    }

    private static PackInfo ToInfo(Pack p) =>
        new(p.Id, p.SizerPackId, p.OutletId, p.OutletName, p.ProductName, p.FruitCount, p.SizerWeightKg, p.ReceivedAt);
}
