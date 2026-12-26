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
        // Ahora lo escribe una persona en Operación, no solo el simulador: un código demasiado largo o con un salto de
        // línea pegado es un error de captura, y la base lo rechazaría con un 500 sin decir por qué.
        if (code.Length > Lot.MaxCodeLength)
            throw new ArgumentException($"El código de lote lleva a lo más {Lot.MaxCodeLength} caracteres.", nameof(code));
        if (code.Any(char.IsControl))
            throw new ArgumentException("El código de lote no puede llevar saltos de línea ni caracteres de control.", nameof(code));

        var lot = await db.Lots.FirstOrDefaultAsync(l => l.Code == code, ct);
        if (lot is null)
        {
            lot = new Lot(code, now);
            db.Lots.Add(lot);
            Changed("lot");
        }
        return lot;
    }

    public Task OnLotCodeReadAsync(string station, string lotCode, DateTimeOffset at, CancellationToken ct) =>
        OnLotCodeReadAsync(station, lotCode, at, requestId: null, ct);

    public Task OnLotCodeReadAsync(
        string station, string lotCode, DateTimeOffset at, string? requestId, CancellationToken ct) =>
        OnLotCodeReadAsync(station, lotCode, at, requestId, resentFromCsv: false, ct);

    /// <param name="requestId">El id que el PLC le dio a la lectura (contrato v1), o null con el contrato provisional.</param>
    /// <param name="resentFromCsv">
    /// La lectura llega del CSV del PLC y STR no la había recibido: estaba caído, y el CSV solo guarda los bins que el
    /// operador dejó pasar. El bin ya está en la línea: se registra como liberado a mano, aunque STR lo hubiera mandado a
    /// revisión, y en un estado aparte para contar cuántos entran así.
    /// </param>
    public async Task OnLotCodeReadAsync(
        string station, string lotCode, DateTimeOffset at, string? requestId, bool resentFromCsv, CancellationToken ct)
    {
        var code = lotCode.Trim();
        InboundBin bin;
        var waiting = requestId is null ? [] : await WaitingDecisionsAsync(station, requestId, ct);

        var lot = code.Length == 0 ? null : await db.Lots.FirstOrDefaultAsync(l => l.Code == code, ct);
        if (resentFromCsv && requestId is not null)
        {
            // El lote no se activa ni se reabre, tampoco uno registrado que esté Pending: el bin pasó mientras STR estaba
            // caído, y activarlo ahora (con ActivateBatchesInSizer encendida) cambiaría el lote que corre en el Sizer. Un
            // lote nuevo queda Pending hasta que llegue una lectura en vivo.
            string? reason = code.Length == 0 ? "Código vacío"
                : lot is null ? "Lote no registrado"
                : lot.Status == LotStatus.Closed ? "Lote ya cerrado"
                : null;
            if (lot is null && code.Length > 0)
            {
                lot = new Lot(code, at);
                db.Lots.Add(lot);
                Changed("lot");
            }
            bin = InboundBin.ReleasedFromCsv(station, code, lot, reason, at, requestId);
            // Solo avisa lo que STR no habría validado; los demás se cuentan en la vista Técnico sin llenar el dashboard
            // de avisos cuando el PLC vacía su CSV.
            if (reason is not null)
                notifier.Queue("warning", new { message = code.Length == 0
                    ? $"Llegó del CSV de {station} un bin sin código que el operador dejó pasar: su fruta no tiene lote."
                    : $"Llegó del CSV de {station} un bin de {code} que el operador dejó pasar ({reason.ToLowerInvariant()}): quedó liberado." });
        }
        else if (code.Length == 0)
        {
            bin = InboundBin.NeedsReview(station, code, "Código vacío", at, requestId);
        }
        else if (lot is null)
        {
            bin = InboundBin.NeedsReview(station, code, "Lote no registrado", at, requestId);
        }
        else if (lot.Status == LotStatus.Closed)
        {
            bin = InboundBin.NeedsReview(station, code, "Lote ya cerrado", at, requestId);
        }
        else
        {
            bin = InboundBin.Validated(station, lot, at, requestId);
            // Si la primera decisión que esperaba esta lectura es un rechazo, el bin no entró a la línea: su lote no se
            // activa (con ActivateBatchesInSizer encendida, cambiaría el lote de toda la máquina). Sobre un bin validado
            // vale la primera decisión, como en ApplyDecisionAsync.
            if (lot.Status == LotStatus.Pending && waiting.FirstOrDefault() is not { Released: false })
                await ActivateAsync(lot, at, ct);
        }

        db.InboundBins.Add(bin);
        if (requestId is not null)
        {
            await LinkWaitingWeightsAsync(bin, station, requestId, at, ct);
            foreach (var decision in waiting) await ApplyDecisionAsync(decision, bin, at, ct);
        }
        Changed("inbound-bin");
    }

    // Las decisiones del botón que llegaron antes que su lectura (el CSV del PLC fuera de orden) la estaban esperando. Se
    // aplican en el orden en que llegaron, igual que si hubieran llegado después de la lectura: la primera que se puede
    // aplicar vale, y las demás quedan ignoradas con su motivo.
    private Task<List<ReceptionDecision>> WaitingDecisionsAsync(string station, string requestId, CancellationToken ct) =>
        db.ReceptionDecisions
            .Where(d => d.Station == station && d.ReadRequestId == requestId
                && d.Outcome == ReceptionDecisionOutcome.WaitingForRead)
            .OrderBy(d => d.Id)
            .ToListAsync(ct);

    /// <summary>
    /// Contrato v1: el operador liberó o rechazó un bin en revisión con el botón del panel de Rochin (ADR 0023), y el PLC
    /// lo avisa. STR solo lo registra. Si la lectura todavía no llega, la decisión espera y se aplica cuando llegue.
    /// Nada aquí lanza por una decisión que no se puede aplicar: el evento se abandonaría tras sus reintentos y detendría
    /// la cola del inbox mientras tanto. Queda guardada con el motivo, a la vista.
    /// </summary>
    /// <param name="sourceKey">La clave del request en el inbox: la decisión se guarda una sola vez por request.</param>
    public async Task OnOperatorDecisionAsync(
        string station, string readRequestId, bool released, string? @operator, DateTimeOffset at, string sourceKey,
        CancellationToken ct)
    {
        var decision = ReceptionDecision.Record(station, readRequestId, released, @operator, at, sourceKey);
        db.ReceptionDecisions.Add(decision);

        var bin = await db.InboundBins.FirstOrDefaultAsync(b => b.Station == station && b.RequestId == readRequestId, ct);
        if (bin is not null) await ApplyDecisionAsync(decision, bin, at, ct);
        Changed("inbound-bin");
    }

    /// <summary>
    /// El PLC reenvió desde su CSV una lectura que STR ya tenía: la respuesta no le llegó, y el CSV solo guarda los bins que
    /// el operador aceptó (M5), así que su fruta entró a la línea. Un bin en revisión, o uno rechazado porque el panel lo
    /// liberó sin lote registrado, queda liberado a mano con el lote de su código, como si la lectura hubiera llegado del
    /// CSV desde el principio. Uno validado o ya liberado no cambia.
    /// </summary>
    public async Task OnStoredReadResentFromCsvAsync(string station, string requestId, DateTimeOffset at, CancellationToken ct)
    {
        // Sin bin, su lectura no se procesó (falló o se abandonó). No se descarta en silencio: el PLC avisa de un bin con
        // fruta en la línea. Falla, se reintenta y, si se abandona, queda a la vista en los eventos sin procesar.
        var bin = await db.InboundBins.FirstOrDefaultAsync(b => b.Station == station && b.RequestId == requestId, ct)
            ?? throw new InvalidOperationException(
                $"Llegó del CSV la lectura {requestId} de {station}, que el operador dejó pasar, pero STR no tiene su bin: " +
                "su lectura no se procesó. Hay que registrar el bin a mano.");
        var rejectedByARelease = bin.Status == InboundBinStatus.Rejected && await db.ReceptionDecisions.AnyAsync(
            d => d.InboundBinId == bin.Id && d.Released && d.Outcome == ReceptionDecisionOutcome.Applied, ct);
        if (bin.Status != InboundBinStatus.PendingReview && !rejectedByARelease) return;

        // Como con una lectura que llega del CSV: el lote no se activa ni se reabre, y uno sin registrar se crea.
        Lot? lot = null;
        if (bin.LotCode.Length > 0)
        {
            lot = await db.Lots.FirstOrDefaultAsync(l => l.Code == bin.LotCode, ct);
            if (lot is null)
            {
                lot = new Lot(bin.LotCode, at);
                db.Lots.Add(lot);
                Changed("lot");
            }
        }
        bin.MarkReleasedFromCsv(lot, at);
        notifier.Queue("warning", new { message = bin.LotCode.Length == 0
            ? $"Llegó del CSV de {station} un bin sin código que STR tenía en revisión: el operador lo dejó pasar y su fruta no tiene lote."
            : $"Llegó del CSV de {station} un bin de {bin.LotCode} que STR tenía en revisión o rechazado: el operador lo dejó pasar y quedó liberado." });
        Changed("inbound-bin");
    }

    private async Task ApplyDecisionAsync(ReceptionDecision decision, InboundBin bin, DateTimeOffset at, CancellationToken ct)
    {
        if (bin.Status == InboundBinStatus.Validated)
        {
            if (decision.Released)
            {
                // El PLC no recibió la respuesta y el operador lo dejó pasar: ya estaba validado, no cambia nada.
                decision.Ignore(bin, "El bin ya estaba validado.");
                return;
            }
            // Si el panel ya había mandado una liberación de esta lectura, el bin entró a la línea y esa decisión vale: un
            // rechazo después no la deshace. Una decisión guardada todavía no tiene Id, así que todas las guardadas son
            // anteriores; entre las que esperaban la lectura, el Id da el orden de llegada.
            var releasedBefore = await db.ReceptionDecisions.AnyAsync(d => d.Station == bin.Station
                && d.ReadRequestId == bin.RequestId && d.Released && (decision.Id == 0 || d.Id < decision.Id), ct);
            if (releasedBefore)
            {
                decision.Ignore(bin, "El panel ya había liberado el bin.");
                notifier.Queue("warning", new { message = $"Llegó otra decisión del panel para un bin de {bin.Station} que ya estaba decidido." });
                return;
            }
            // La respuesta se perdió y el operador no lo dejó pasar: la fruta no entró a la línea (ADR 0023).
            bin.RejectAfterValidation(decision.DecidedBy, decision.DecidedAt);
            decision.AppliedTo(bin, at);
            notifier.Queue("warning", new { message = $"El panel rechazó un bin de {bin.Station} que STR había validado." });
            return;
        }
        if (bin.Status == InboundBinStatus.ReleasedFromCsv && decision.Released)
        {
            // La liberación del panel de un bin que STR ya registró desde el CSV: dice lo mismo.
            decision.Ignore(bin, "El bin ya estaba liberado: llegó del CSV del PLC.");
            return;
        }
        if (bin.Status != InboundBinStatus.PendingReview)
        {
            decision.Ignore(bin, "El bin ya tenía otra decisión.");
            notifier.Queue("warning", new { message = $"Llegó otra decisión del panel para un bin de {bin.Station} que ya estaba decidido." });
            return;
        }
        if (decision.Released && (bin.LotCode.Length == 0
            || !await db.Lots.AnyAsync(l => l.Code == bin.LotCode, ct)))
        {
            // Un bin liberado sin lote registrado se saca de la línea a mano (decisión del 22 de diciembre, ADR 0023):
            // STR no crea el lote ni lo liga a otro.
            bin.Reject(decision.DecidedBy, decision.DecidedAt);
            decision.AppliedTo(bin, at, bin.LotCode.Length == 0
                ? "Liberado en el panel sin código de lote: se saca de la línea a mano."
                : "Liberado en el panel con un lote no registrado: se saca de la línea a mano.");
            notifier.Queue("warning", new { message = $"Un bin de {bin.Station} liberado en el panel no tiene lote registrado: hay que sacarlo de la línea." });
            return;
        }

        if (decision.Released) await ReleaseAsync(bin, decision.DecidedBy, decision.DecidedAt, ct);
        else bin.Reject(decision.DecidedBy, decision.DecidedAt);
        decision.AppliedTo(bin, at);
    }

    // Un peso que llegó antes que su lectura (el CSV del PLC fuera de orden, o la lectura respondió 503 y el peso no)
    // la estaba esperando. El primero queda en el bin; si hay más, serían repesajes (E5) y siguen sin bin.
    private async Task LinkWaitingWeightsAsync(
        InboundBin bin, string station, string requestId, DateTimeOffset at, CancellationToken ct)
    {
        var waiting = await db.UnlinkedWeights
            .Where(w => w.Station == station && w.ReadRequestId == requestId && w.LinkedAt == null)
            .OrderBy(w => w.Id)
            .ToListAsync(ct);
        if (waiting.Count == 0) return;

        waiting[0].LinkTo(bin, at);
        foreach (var other in waiting.Skip(1)) other.ReadingWasAlreadyWeighed();
        Changed("unlinked-weight");
    }

    /// <summary>
    /// Contrato provisional: el peso va a la lectura validada o liberada más antigua sin peso de la estación, y se salta
    /// las que están en revisión (defecto conocido, README «Pendientes»). Si no hay ninguna, queda como peso sin lectura.
    /// Nunca toma una lectura del contrato v1: esa espera el peso que trae su id, y si este se la llevara, el peso bueno
    /// se quedaría sin bin y el lote cargaría uno ajeno.
    /// </summary>
    /// <param name="sourceKey">La clave del evento en el inbox: el peso sin lectura se guarda una sola vez por evento.</param>
    public async Task OnInboundBinWeighedAsync(
        string station, decimal netWeightKg, DateTimeOffset at, string sourceKey, CancellationToken ct)
    {
        var bin = await db.InboundBins
            .Where(b => b.Station == station && b.NetWeightKg == null && b.RequestId == null
                && (b.Status == InboundBinStatus.Validated || b.Status == InboundBinStatus.Released))
            .OrderBy(b => b.Id)
            .FirstOrDefaultAsync(ct);

        if (bin is null)
        {
            db.UnlinkedWeights.Add(UnlinkedWeight.Record(
                station, netWeightKg, at, sourceKey, readRequestId: null, UnlinkedWeight.NoReadingAvailable));
            notifier.Queue("warning", new { message = $"Llegó un peso de {netWeightKg} kg en {station} sin bin pendiente." });
            Changed("unlinked-weight");
            return;
        }

        bin.SetWeight(netWeightKg, at);
        Changed("inbound-bin");
    }

    /// <summary>
    /// Contrato v1: el peso trae el id de su lectura y queda en ese bin, esté como esté. Si la lectura todavía no llega,
    /// o ya tiene peso, queda como peso sin lectura; en el primer caso se liga cuando llega.
    /// </summary>
    public async Task OnInboundWeightForReadAsync(
        string station, string readRequestId, decimal netWeightKg, DateTimeOffset at, string sourceKey,
        CancellationToken ct)
    {
        var bin = await db.InboundBins.FirstOrDefaultAsync(b => b.Station == station && b.RequestId == readRequestId, ct);
        if (bin is not null && bin.NetWeightKg is null)
        {
            bin.SetOwnWeight(netWeightKg, at);
            Changed("inbound-bin");
            return;
        }

        var reason = bin is null ? UnlinkedWeight.ReadingNotYetReceived : UnlinkedWeight.ReadingAlreadyWeighed;
        db.UnlinkedWeights.Add(UnlinkedWeight.Record(station, netWeightKg, at, sourceKey, readRequestId, reason));
        Changed("unlinked-weight");
    }

    public async Task ReleaseInboundBinAsync(long id, string user, DateTimeOffset now, CancellationToken ct)
    {
        var bin = await db.InboundBins.FirstOrDefaultAsync(b => b.Id == id, ct)
            ?? throw new KeyNotFoundException($"No existe el bin de entrada {id}.");
        await ReleaseAsync(bin, user, now, ct);
    }

    private async Task ReleaseAsync(InboundBin bin, string user, DateTimeOffset now, CancellationToken ct)
    {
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

        lot.Activate(batchId, now, await db.NextLotActivationOrderAsync(ct));
        Changed("lot");
    }

    // ---------- Etapa 1 y 2: eventos del Sizer ----------

    /// <summary>
    /// El lote llegó al pesaje del Sizer: se cierran los lotes activos que STR activó antes que él. Uno activado después
    /// es el siguiente, no uno anterior: el BatchChange llega unos 2 minutos después de ChangeBatch, cuando la fruta pasa
    /// al pesaje, y en ese tiempo ya pudo leerse el primer bin del lote siguiente. Cerrarlo mandaría sus bins a revisión.
    /// El orden es el de STR (ActivationOrder), el mismo en que mandó ChangeBatch, y no la hora del PLC.
    /// </summary>
    public async Task OnBatchChangedAsync(int sizerBatchId, Guid? sizerBatchGuid, DateTimeOffset at, CancellationToken ct)
    {
        var lot = await db.Lots.FirstOrDefaultAsync(l => l.SizerBatchId == sizerBatchId, ct);
        if (lot is null) return; // Lote creado fuera de STR.

        if (sizerBatchGuid is { } guid) lot.AttachSizerGuid(guid);

        var others = await db.Lots
            .Where(l => l.Status == LotStatus.Active && l.Id != lot.Id && l.ActivationOrder < lot.ActivationOrder)
            .ToListAsync(ct);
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
