using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Domain.Traceability;

namespace Str.Application.Traceability;

/// <summary>
/// Reglas de trazabilidad. No guarda: quien lo llama (el worker del inbox o un endpoint)
/// confirma todo junto con SaveChanges, para que cada evento se aplique completo o no se aplique.
/// </summary>
public sealed class TraceabilityService(
    IStrDbContext db,
    IOutbox outbox,
    ISizerGateway sizer,
    IRealtimeNotifier notifier,
    TraceabilityOptions options)
{
    // ---------- Etapa 1: entrada ----------

    public async Task<Lot> RegisterLotAsync(string code, DateTimeOffset now, CancellationToken ct)
    {
        code = code.Trim();
        if (code.Length == 0) throw new ArgumentException("El código de lote está vacío.", nameof(code));

        var lot = await db.Lots.FirstOrDefaultAsync(l => l.Code == code, ct);
        if (lot is null)
        {
            lot = new Lot(code, now);
            db.Lots.Add(lot);
            Changed("lot");
        }
        return lot;
    }

    public async Task OnLotCodeReadAsync(string station, string lotCode, DateTimeOffset at, CancellationToken ct)
    {
        var code = lotCode.Trim();
        InboundBin bin;

        var lot = code.Length == 0 ? null : await db.Lots.FirstOrDefaultAsync(l => l.Code == code, ct);
        if (code.Length == 0)
        {
            bin = InboundBin.NeedsReview(station, code, "Código vacío", at);
        }
        else if (lot is null)
        {
            bin = InboundBin.NeedsReview(station, code, "Lote no registrado", at);
        }
        else if (lot.Status == LotStatus.Closed)
        {
            bin = InboundBin.NeedsReview(station, code, "Lote ya cerrado", at);
        }
        else
        {
            bin = InboundBin.Validated(station, lot, at);
            if (lot.Status == LotStatus.Pending) await ActivateAsync(lot, at, ct);
        }

        db.InboundBins.Add(bin);
        Changed("inbound-bin");
    }

    public async Task OnInboundBinWeighedAsync(string station, decimal netWeightKg, DateTimeOffset at, CancellationToken ct)
    {
        var bin = await db.InboundBins
            .Where(b => b.Station == station && b.NetWeightKg == null
                && (b.Status == InboundBinStatus.Validated || b.Status == InboundBinStatus.Released))
            .OrderBy(b => b.Id)
            .FirstOrDefaultAsync(ct);

        if (bin is null)
        {
            // El evento queda en el inbox; aquí solo se avisa.
            notifier.Queue("warning", new { message = $"Llegó un peso de {netWeightKg} kg en {station} sin bin pendiente." });
            return;
        }

        bin.SetWeight(netWeightKg, at);
        Changed("inbound-bin");
    }

    public async Task ReleaseInboundBinAsync(long id, string user, DateTimeOffset now, CancellationToken ct)
    {
        var bin = await db.InboundBins.FirstOrDefaultAsync(b => b.Id == id, ct)
            ?? throw new KeyNotFoundException($"No existe el bin de entrada {id}.");

        var lot = await db.Lots.FirstOrDefaultAsync(l => l.Code == bin.LotCode, ct);
        if (lot is null)
        {
            if (bin.LotCode.Length == 0)
                throw new InvalidOperationException("No se puede liberar un bin sin código de lote.");
            lot = new Lot(bin.LotCode, now);
            db.Lots.Add(lot);
        }
        lot.Reopen();

        bin.Release(lot, user, now);
        if (lot.Status == LotStatus.Pending) await ActivateAsync(lot, now, ct);
        Changed("inbound-bin");
    }

    public async Task RejectInboundBinAsync(long id, string user, DateTimeOffset now, CancellationToken ct)
    {
        var bin = await db.InboundBins.FirstOrDefaultAsync(b => b.Id == id, ct)
            ?? throw new KeyNotFoundException($"No existe el bin de entrada {id}.");
        bin.Reject(user, now);
        Changed("inbound-bin");
    }

    private async Task ActivateAsync(Lot lot, DateTimeOffset now, CancellationToken ct)
    {
        int? batchId = null;

        if (options.ActivateBatchesInSizer)
        {
            // Si un intento anterior ya creó el lote en el Sizer, se reutiliza en vez de crear otro.
            var current = await sizer.GetCurrentBatchesAsync(ct);
            var existing = current.FirstOrDefault(b => b.Name == lot.Code);
            if (existing is not null)
            {
                batchId = existing.Id;
                lot.AttachSizerGuid(existing.Guid);
            }
            else
            {
                var id = await sizer.ChangeBatchAsync(lot.Code, ct);
                if (id < 0) throw new InvalidOperationException($"El Sizer rechazó el cambio al lote {lot.Code}.");
                batchId = id;
            }
        }

        lot.Activate(batchId, now);
        Changed("lot");
    }

    // ---------- Etapa 1 y 2: eventos del Sizer ----------

    /// <summary>El lote nuevo llegó al pesaje del Sizer: se cierran los demás lotes activos.</summary>
    public async Task OnBatchChangedAsync(int sizerBatchId, Guid? sizerBatchGuid, DateTimeOffset at, CancellationToken ct)
    {
        var lot = await db.Lots.FirstOrDefaultAsync(l => l.SizerBatchId == sizerBatchId, ct);
        if (lot is null) return; // Lote creado fuera de STR.

        if (sizerBatchGuid is { } guid) lot.AttachSizerGuid(guid);

        var others = await db.Lots.Where(l => l.Status == LotStatus.Active && l.Id != lot.Id).ToListAsync(ct);
        foreach (var other in others) other.Close(at);
        Changed("lot");
    }

    public async Task OnPackCompleteAsync(PackCompleted e, DateTimeOffset at, CancellationToken ct)
    {
        if (options.BinOutletIds.Length > 0 && !options.BinOutletIds.Contains(e.OutletId)) return;

        var exists = await db.Packs.AnyAsync(p => p.SizerBatchGuid == e.BatchGuid && p.SizerPackId == e.PackId, ct);
        if (exists) return;

        var pack = new Pack
        {
            SizerBatchGuid = e.BatchGuid,
            SizerPackId = e.PackId,
            OutletId = e.OutletId,
            OutletName = e.OutletName,
            ProductName = e.ProductName,
            FruitCount = e.FruitCount,
            SizerWeightKg = e.WeightKg,
            ReceivedAt = at,
            Lots = e.Lots.Select(l => new PackLot
            {
                SizerBatchId = l.SizerBatchId,
                BatchName = l.BatchName,
                FruitCount = l.FruitCount,
                WeightKg = l.WeightKg,
            }).ToList(),
        };
        db.Packs.Add(pack);

        // Si el bin ya pasó por el pesador antes de que llegara el evento, se liga ahora.
        var waiting = await db.OutboundBins
            .Where(b => b.OutletId == e.OutletId && b.PackId == null)
            .OrderBy(b => b.Id)
            .FirstOrDefaultAsync(ct);
        if (waiting is not null)
        {
            waiting.Pack = pack;
            await QueueErpAsync(waiting, pack, at, ct);
        }

        Changed("pack");
    }

    // ---------- Etapa 3: salida ----------

    public async Task OnOutboundBinWeighedAsync(
        string station, string binCode, int outletId, decimal? netWeightKg, DateTimeOffset at, CancellationToken ct)
    {
        var bin = new OutboundBin
        {
            Station = station,
            BinCode = binCode.Trim(),
            OutletId = outletId,
            NetWeightKg = netWeightKg,
            ReadAt = at,
        };
        db.OutboundBins.Add(bin);

        var pack = await db.Packs
            .Include(p => p.Lots)
            .Where(p => p.OutletId == outletId && p.OutboundBin == null)
            .OrderBy(p => p.Id)
            .FirstOrDefaultAsync(ct);
        if (pack is not null)
        {
            bin.Pack = pack;
            await QueueErpAsync(bin, pack, at, ct);
        }

        Changed("outbound-bin");
    }

    private async Task QueueErpAsync(OutboundBin bin, Pack pack, DateTimeOffset now, CancellationToken ct)
    {
        if (bin.NetWeightKg is null || bin.ErpQueuedAt is not null) return;

        var batchIds = pack.Lots.Select(l => l.SizerBatchId).Distinct().ToList();
        var known = await db.Lots
            .Where(l => l.SizerBatchId != null && batchIds.Contains(l.SizerBatchId.Value))
            .Select(l => new { BatchId = l.SizerBatchId!.Value, l.Code })
            .ToListAsync(ct);

        var payload = JsonSerializer.Serialize(new
        {
            binCode = bin.BinCode,
            outletId = bin.OutletId,
            outletName = pack.OutletName,
            productName = pack.ProductName,
            netWeightKg = bin.NetWeightKg,
            sizerWeightKg = pack.SizerWeightKg,
            fruitCount = pack.FruitCount,
            weighedAt = bin.ReadAt,
            lots = pack.Lots.Select(l => new
            {
                lotCode = known.FirstOrDefault(k => k.BatchId == l.SizerBatchId)?.Code ?? l.BatchName,
                fruitCount = l.FruitCount,
                weightKg = l.WeightKg,
            }),
        });

        // La clave viaja al ERP: si el envío se repite, el destino puede reconocerlo.
        outbox.Enqueue(options.ErpDestination, ErpMessages.KeyFor(bin.PublicId), ErpMessages.OutboundBinCompleted, payload);
        bin.ErpQueuedAt = now;
    }

    private void Changed(string kind) => notifier.Queue("changed", new { kind });
}
