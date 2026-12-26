using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Domain.Traceability;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

[Collection(PostgresCollection.Name)]
public sealed class TraceabilityServiceTests(PostgresFixture pg) : IAsyncLifetime
{
    private const string In = "recepcion";
    private const string Out = "salida";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeSizerGateway _sizer = new();
    private readonly RecordingNotifier _notifier = new();
    private TraceabilityOptions _options = new();

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // Cada llamada usa su propio contexto y su propio SaveChanges, igual que un evento del inbox.
    private async Task Act(Func<TraceabilityService, Task> action)
    {
        await using var db = pg.CreateContext();
        var service = new TraceabilityService(db, new EfOutbox(db), _sizer, _notifier, _options);
        await action(service);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<T> Query<T>(Func<StrDbContext, Task<T>> query)
    {
        await using var db = pg.CreateContext();
        return await query(db);
    }

    private Task Register(string code) => Act(s => s.RegisterLotAsync(code, T0, Ct));

    private Task Read(string code, int minute = 0) => Act(s => s.OnLotCodeReadAsync(In, code, T0.AddMinutes(minute), Ct));

    private static PackCompleted PackOf(long packId, int outlet, params (int BatchId, string Name, int Count, decimal Kg)[] lots) =>
        new("guid-1", packId, outlet, $"BF{outlet}", "Producto", lots.Sum(l => l.Count), lots.Sum(l => l.Kg),
            lots.Select(l => new PackLotData(l.BatchId, l.Name, l.Count, l.Kg)).ToList());

    // ---------- Entrada ----------

    [Fact]
    public async Task Valid_lot_validates_the_bin_and_activates_the_lot()
    {
        await Register("L-001");

        await Read("L-001");

        var bin = await Query(db => db.InboundBins.SingleAsync(Ct));
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal(InboundBinStatus.Validated, bin.Status);
        Assert.Equal(lot.Id, bin.LotId);
        Assert.Equal(LotStatus.Active, lot.Status);
    }

    [Fact]
    public async Task Registering_the_same_lot_twice_keeps_one()
    {
        await Register("L-001");
        await Register(" L-001 ");

        Assert.Equal(1, await Query(db => db.Lots.CountAsync(Ct)));
    }

    [Fact]
    public async Task Unknown_lot_leaves_the_bin_in_review()
    {
        await Read("NO-EXISTE");

        var bin = await Query(db => db.InboundBins.SingleAsync(Ct));
        Assert.Equal(InboundBinStatus.PendingReview, bin.Status);
        Assert.Equal("Lote no registrado", bin.ReviewReason);
        Assert.Equal(0, await Query(db => db.Lots.CountAsync(Ct)));
    }

    [Fact]
    public async Task Empty_code_leaves_the_bin_in_review()
    {
        await Read("   ");

        var bin = await Query(db => db.InboundBins.SingleAsync(Ct));
        Assert.Equal(InboundBinStatus.PendingReview, bin.Status);
    }

    [Fact]
    public async Task Releasing_a_bin_creates_and_activates_its_lot()
    {
        await Read("NUEVO");
        var id = await Query(db => db.InboundBins.Select(b => b.Id).SingleAsync(Ct));

        await Act(s => s.ReleaseInboundBinAsync(id, "ana", T0, Ct));

        var bin = await Query(db => db.InboundBins.SingleAsync(Ct));
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal(InboundBinStatus.Released, bin.Status);
        Assert.Equal("ana", bin.ReviewedBy);
        Assert.Equal("NUEVO", lot.Code);
        Assert.Equal(LotStatus.Active, lot.Status);
    }

    [Fact]
    public async Task A_bin_cannot_be_reviewed_twice()
    {
        await Read("NUEVO");
        var id = await Query(db => db.InboundBins.Select(b => b.Id).SingleAsync(Ct));
        await Act(s => s.RejectInboundBinAsync(id, "ana", T0, Ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Act(s => s.ReleaseInboundBinAsync(id, "ana", T0, Ct)));

        var bin = await Query(db => db.InboundBins.SingleAsync(Ct));
        Assert.Equal(InboundBinStatus.Rejected, bin.Status);
    }

    [Fact]
    public async Task Reviewing_a_missing_bin_fails()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Act(s => s.RejectInboundBinAsync(999, "ana", T0, Ct)));
    }

    [Fact]
    public async Task Inbound_weight_goes_to_the_oldest_bin_without_weight()
    {
        await Register("L-001");
        await Read("L-001", 0);
        await Read("L-001", 1);

        await Act(s => s.OnInboundBinWeighedAsync(In, 410.5m, T0.AddMinutes(2), $"{In}:peso-{Guid.NewGuid()}", Ct));

        var bins = await Query(db => db.InboundBins.OrderBy(b => b.Id).ToListAsync(Ct));
        Assert.Equal(410.5m, bins[0].NetWeightKg);
        Assert.Null(bins[1].NetWeightKg);
    }

    [Fact]
    public async Task Inbound_weight_skips_bins_in_review()
    {
        await Read("NO-EXISTE");

        await Act(s => s.OnInboundBinWeighedAsync(In, 410.5m, T0, $"{In}:peso-{Guid.NewGuid()}", Ct));

        var bin = await Query(db => db.InboundBins.SingleAsync(Ct));
        Assert.Null(bin.NetWeightKg);
        Assert.Contains("warning", _notifier.Queued);
    }

    [Fact]
    public async Task A_weight_with_no_reading_to_take_it_is_kept_as_a_weight_without_reading()
    {
        // Antes se descartaba sin dejar rastro.
        await Read("NO-EXISTE");

        await Act(s => s.OnInboundBinWeighedAsync(In, 410.5m, T0.AddMinutes(1), "recepcion:77", Ct));

        var weight = await Query(db => db.UnlinkedWeights.SingleAsync(Ct));
        Assert.Equal((In, 410.5m, T0.AddMinutes(1), "recepcion:77"), (weight.Station, weight.NetWeightKg, weight.WeighedAt, weight.SourceKey));
        Assert.Null(weight.ReadRequestId);
        Assert.Equal(UnlinkedWeight.NoReadingAvailable, weight.Reason);
        Assert.Null(weight.LinkedAt);
    }

    [Fact]
    public async Task The_same_event_leaves_at_most_one_weight_without_reading()
    {
        // El inbox ya lo evita; el índice UNIQUE es la última defensa.
        await Act(s => s.OnInboundBinWeighedAsync(In, 410.5m, T0, "recepcion:77", Ct));

        await Assert.ThrowsAsync<DbUpdateException>(() => Act(s => s.OnInboundBinWeighedAsync(In, 410.5m, T0, "recepcion:77", Ct)));
        Assert.Equal(1, await Query(db => db.UnlinkedWeights.CountAsync(Ct)));
    }

    // ---------- Recepción con el contrato v1: el peso trae el id de su lectura ----------

    private Task ReadV1(string code, string requestId, int minute = 0) =>
        Act(s => s.OnLotCodeReadAsync(In, code, T0.AddMinutes(minute), requestId, Ct));

    private Task WeighV1(string readRequestId, decimal kg, string weightId, int minute = 1) =>
        Act(s => s.OnInboundWeightForReadAsync(In, readRequestId, kg, T0.AddMinutes(minute), $"v1:{In}:{weightId}", Ct));

    [Fact]
    public async Task A_weight_goes_to_its_own_reading_even_in_review_and_not_to_the_oldest()
    {
        await Register("L-001");
        await ReadV1("L-001", "R-1");
        await ReadV1("NO-EXISTE", "R-2", 1);

        await WeighV1("R-2", 380m, "W-2");

        var bins = await Query(db => db.InboundBins.OrderBy(b => b.Id).ToListAsync(Ct));
        Assert.Equal("R-1", bins[0].RequestId);
        Assert.Null(bins[0].NetWeightKg);
        Assert.Equal(InboundBinStatus.PendingReview, bins[1].Status);
        Assert.Equal(380m, bins[1].NetWeightKg);
        Assert.Empty(await Query(db => db.UnlinkedWeights.ToListAsync(Ct)));

        // Liberado, conserva su peso y queda en su lote.
        await Act(s => s.ReleaseInboundBinAsync(bins[1].Id, "ana", T0.AddMinutes(5), Ct));
        var released = await Query(db => db.InboundBins.SingleAsync(b => b.Id == bins[1].Id, Ct));
        Assert.Equal((InboundBinStatus.Released, 380m), (released.Status, released.NetWeightKg));
    }

    [Fact]
    public async Task A_weight_that_arrives_before_its_reading_waits_and_is_linked_when_the_reading_comes()
    {
        await Register("L-001");
        await WeighV1("R-1", 401.2m, "W-1", minute: 1);
        await WeighV1("R-1", 399m, "W-1b", minute: 2);

        var waiting = await Query(db => db.UnlinkedWeights.OrderBy(w => w.Id).ToListAsync(Ct));
        Assert.All(waiting, w => Assert.Equal(UnlinkedWeight.ReadingNotYetReceived, w.Reason));
        Assert.All(waiting, w => Assert.Equal("R-1", w.ReadRequestId));

        // Una lectura de otra estación con el mismo id no se lleva el peso: el id es único por estación.
        await Act(s => s.OnLotCodeReadAsync("otra-estacion", "L-001", T0.AddMinutes(2), "R-1", Ct));
        Assert.Equal(2, await Query(db => db.UnlinkedWeights.CountAsync(w => w.LinkedAt == null, Ct)));

        await ReadV1("L-001", "R-1", 3);

        var bin = await Query(db => db.InboundBins.SingleAsync(b => b.Station == In, Ct));
        Assert.Equal((401.2m, T0.AddMinutes(1)), (bin.NetWeightKg, bin.WeighedAt));
        var weights = await Query(db => db.UnlinkedWeights.OrderBy(w => w.Id).ToListAsync(Ct));
        // El primero queda ligado, con la constancia; el segundo sería un repesaje y sigue sin bin.
        Assert.Equal((bin.Id, T0.AddMinutes(3)), (weights[0].LinkedInboundBinId, weights[0].LinkedAt));
        Assert.Null(weights[1].LinkedAt);
        Assert.Equal(UnlinkedWeight.ReadingAlreadyWeighed, weights[1].Reason);
    }

    [Fact]
    public async Task A_second_weight_for_the_same_reading_does_not_replace_the_first()
    {
        await Register("L-001");
        await ReadV1("L-001", "R-1");
        await WeighV1("R-1", 401.2m, "W-1");

        await WeighV1("R-1", 380m, "W-2", minute: 2);

        Assert.Equal(401.2m, (await Query(db => db.InboundBins.SingleAsync(Ct))).NetWeightKg);
        var second = await Query(db => db.UnlinkedWeights.SingleAsync(Ct));
        Assert.Equal((380m, UnlinkedWeight.ReadingAlreadyWeighed), (second.NetWeightKg, second.Reason));
    }

    [Fact]
    public async Task A_weight_of_the_provisional_contract_never_takes_a_reading_of_the_v1()
    {
        // Las dos conviven en la misma estación mientras el simulador siga con el contrato provisional.
        await Register("L-001");
        await ReadV1("L-001", "R-1");
        await Read("L-001", 1);

        await Act(s => s.OnInboundBinWeighedAsync(In, 500m, T0.AddMinutes(2), "recepcion:9", Ct));
        await WeighV1("R-1", 480m, "W-1", minute: 3);

        var bins = await Query(db => db.InboundBins.OrderBy(b => b.Id).ToListAsync(Ct));
        Assert.Equal(("R-1", 480m), (bins[0].RequestId, bins[0].NetWeightKg));
        Assert.Equal(((string?)null, 500m), (bins[1].RequestId, bins[1].NetWeightKg));
        Assert.Empty(await Query(db => db.UnlinkedWeights.ToListAsync(Ct)));
    }

    [Fact]
    public async Task A_provisional_weight_with_only_v1_readings_left_is_kept_without_reading()
    {
        await Register("L-001");
        await ReadV1("L-001", "R-1");

        await Act(s => s.OnInboundBinWeighedAsync(In, 500m, T0.AddMinutes(2), "recepcion:9", Ct));

        Assert.Null((await Query(db => db.InboundBins.SingleAsync(Ct))).NetWeightKg);
        Assert.Equal(UnlinkedWeight.NoReadingAvailable, (await Query(db => db.UnlinkedWeights.SingleAsync(Ct))).Reason);
    }

    [Fact]
    public async Task Two_readings_with_the_same_id_and_station_are_refused_by_the_database()
    {
        // El inbox ya lo evita con la clave «v1:estación:id»; el índice UNIQUE es la última defensa.
        await Register("L-001");
        await ReadV1("L-001", "R-1");

        await Assert.ThrowsAsync<DbUpdateException>(() => ReadV1("L-001", "R-1", 1));
        await Act(s => s.OnLotCodeReadAsync("otra-estacion", "L-001", T0, "R-1", Ct));
        Assert.Equal(2, await Query(db => db.InboundBins.CountAsync(Ct)));
    }

    // ---------- Activación en el Sizer ----------

    [Fact]
    public async Task Lot_is_activated_in_the_sizer_once()
    {
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Register("L-001");

        await Read("L-001", 0);
        await Read("L-001", 1);

        Assert.Equal(new[] { "L-001" }, _sizer.ChangeBatchCalls);
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal(100, lot.SizerBatchId);
    }

    [Fact]
    public async Task Existing_sizer_batch_with_the_same_name_is_reused()
    {
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        var guid = Guid.NewGuid();
        _sizer.Current.Add(new SizerBatchInfo(55, guid, "L-001"));
        await Register("L-001");

        await Read("L-001");

        Assert.Empty(_sizer.ChangeBatchCalls);
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal(55, lot.SizerBatchId);
        Assert.Equal(guid, lot.SizerBatchGuid);
    }

    [Fact]
    public async Task Sizer_rejection_fails_the_event_and_saves_nothing()
    {
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        _sizer.RejectChanges = true;
        await Register("L-001");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Read("L-001"));

        Assert.Equal(0, await Query(db => db.InboundBins.CountAsync(Ct)));
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal(LotStatus.Pending, lot.Status);
    }

    [Fact]
    public async Task The_batch_change_of_an_older_lot_does_not_close_the_lot_activated_after_it()
    {
        // ChangeBatch de A a las 12:00, el primer bin de B a las 12:01 y el BatchChange de A a las 12:02, cuando la fruta
        // de A llega al pesaje: B es el siguiente, no uno anterior.
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Register("L-A");
        await Register("L-B");
        await Read("L-A", 0);
        await Read("L-B", 1);
        var a = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-A", Ct));
        var b = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-B", Ct));

        await Act(s => s.OnBatchChangedAsync(a.SizerBatchId!.Value, Guid.NewGuid(), T0.AddMinutes(2), Ct));

        Assert.Equal(LotStatus.Active, (await Query(db => db.Lots.SingleAsync(l => l.Code == "L-B", Ct))).Status);
        await Read("L-B", 2);
        Assert.Equal(InboundBinStatus.Validated,
            (await Query(db => db.InboundBins.OrderByDescending(x => x.Id).FirstAsync(Ct))).Status);

        // Cuando B llega al pesaje, cierra a A.
        await Act(s => s.OnBatchChangedAsync(b.SizerBatchId!.Value, Guid.NewGuid(), T0.AddMinutes(3), Ct));
        Assert.Equal(LotStatus.Closed, (await Query(db => db.Lots.SingleAsync(l => l.Code == "L-A", Ct))).Status);
        Assert.Equal(LotStatus.Active, (await Query(db => db.Lots.SingleAsync(l => l.Code == "L-B", Ct))).Status);
    }

    [Fact]
    public async Task The_order_is_the_one_in_which_str_activated_the_lots_not_the_plc_clock()
    {
        // La estación 2 tiene el reloj 30 s atrasado: el primer bin de B dice 11:59:50, pero STR lo procesa después de A
        // (12:00:00) y le manda ChangeBatch(B) después. Para el Sizer, B va detrás de A.
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Register("L-A");
        await Register("L-B");
        await Act(s => s.OnLotCodeReadAsync("estacion-1", "L-A", T0, Ct));
        await Act(s => s.OnLotCodeReadAsync("estacion-2", "L-B", T0.AddSeconds(-10), Ct));
        var a = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-A", Ct));
        var b = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-B", Ct));
        Assert.True(a.ActivationOrder < b.ActivationOrder);

        await Act(s => s.OnBatchChangedAsync(a.SizerBatchId!.Value, Guid.NewGuid(), T0.AddMinutes(2), Ct));
        Assert.Equal(LotStatus.Active, (await Query(db => db.Lots.SingleAsync(l => l.Code == "L-B", Ct))).Status);

        await Act(s => s.OnBatchChangedAsync(b.SizerBatchId!.Value, Guid.NewGuid(), T0.AddMinutes(3), Ct));
        Assert.Equal(LotStatus.Closed, (await Query(db => db.Lots.SingleAsync(l => l.Code == "L-A", Ct))).Status);
    }

    [Fact]
    public async Task Batch_change_closes_the_other_active_lots_and_a_closed_lot_goes_to_review()
    {
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Register("L-001");
        await Register("L-002");
        await Read("L-001");
        await Read("L-002");
        var second = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-002", Ct));

        await Act(s => s.OnBatchChangedAsync(second.SizerBatchId!.Value, Guid.NewGuid(), T0.AddMinutes(5), Ct));

        var first = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-001", Ct));
        second = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-002", Ct));
        Assert.Equal(LotStatus.Closed, first.Status);
        Assert.Equal(LotStatus.Active, second.Status);
        Assert.NotNull(second.SizerBatchGuid);

        await Read("L-001", 6);

        var last = await Query(db => db.InboundBins.OrderByDescending(b => b.Id).FirstAsync(Ct));
        Assert.Equal(InboundBinStatus.PendingReview, last.Status);
        Assert.Equal("Lote ya cerrado", last.ReviewReason);
    }

    [Fact]
    public async Task Batch_change_of_a_lot_unknown_to_str_changes_nothing()
    {
        await Register("L-001");
        await Read("L-001");

        await Act(s => s.OnBatchChangedAsync(12345, null, T0, Ct));

        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal(LotStatus.Active, lot.Status);
    }

    // ---------- Packs ----------

    [Fact]
    public async Task Repeated_pack_is_stored_once()
    {
        var pack = PackOf(900, 1, (7, "L-001", 1800, 380m));

        await Act(s => s.OnPackCompleteAsync(pack, T0, Ct));
        await Act(s => s.OnPackCompleteAsync(pack, T0, Ct));

        Assert.Equal(1, await Query(db => db.Packs.CountAsync(Ct)));
    }

    [Fact]
    public async Task Pack_with_two_lots_keeps_the_breakdown()
    {
        await Act(s => s.OnPackCompleteAsync(PackOf(900, 1, (7, "L-001", 1200, 250m), (8, "L-002", 600, 130m)), T0, Ct));

        var pack = await Query(db => db.Packs.Include(p => p.Lots).SingleAsync(Ct));
        Assert.Equal(1800, pack.FruitCount);
        Assert.Equal(380m, pack.SizerWeightKg);
        Assert.Equal(new[] { 7, 8 }, pack.Lots.OrderBy(l => l.SizerBatchId).Select(l => l.SizerBatchId).ToArray());
    }

    [Fact]
    public async Task Pack_from_an_outlet_that_does_not_fill_bins_is_ignored()
    {
        _options = new TraceabilityOptions { BinOutletIds = [1, 2, 3] };

        await Act(s => s.OnPackCompleteAsync(PackOf(900, 9, (7, "L-001", 10, 2m)), T0, Ct));

        Assert.Equal(0, await Query(db => db.Packs.CountAsync(Ct)));
    }

    // ---------- Salida ----------

    [Fact]
    public async Task Bin_after_pack_is_linked_and_queued_once()
    {
        await Act(s => s.OnPackCompleteAsync(PackOf(900, 1, (7, "L-001", 1800, 380m)), T0, Ct));

        await Act(s => s.OnOutboundBinWeighedAsync(Out, "BIN-1", 1, 381.2m, T0.AddMinutes(1), Ct));

        var bin = await Query(db => db.OutboundBins.SingleAsync(Ct));
        var outbox = await Query(db => db.Outbox.ToListAsync(Ct));
        Assert.NotNull(bin.PackId);
        Assert.NotNull(bin.ErpQueuedAt);
        var message = Assert.Single(outbox);
        Assert.Equal($"outbound-bin:{bin.PublicId}", message.IdempotencyKey);
        Assert.Contains("BIN-1", message.Payload);
        Assert.Contains("L-001", message.Payload);
    }

    [Fact]
    public async Task Bin_before_pack_waits_and_is_linked_when_the_pack_arrives()
    {
        await Act(s => s.OnOutboundBinWeighedAsync(Out, "BIN-1", 1, 381.2m, T0, Ct));
        var waiting = await Query(db => db.OutboundBins.SingleAsync(Ct));
        Assert.Null(waiting.PackId);
        Assert.Equal(0, await Query(db => db.Outbox.CountAsync(Ct)));

        await Act(s => s.OnPackCompleteAsync(PackOf(900, 1, (7, "L-001", 1800, 380m)), T0.AddMinutes(1), Ct));

        var bin = await Query(db => db.OutboundBins.SingleAsync(Ct));
        Assert.NotNull(bin.PackId);
        Assert.Equal(1, await Query(db => db.Outbox.CountAsync(Ct)));
    }

    [Fact]
    public async Task Bins_are_linked_to_packs_of_the_same_outlet_in_order()
    {
        await Act(s => s.OnPackCompleteAsync(PackOf(900, 1, (7, "L-001", 10, 2m)), T0, Ct));
        await Act(s => s.OnPackCompleteAsync(PackOf(901, 2, (7, "L-001", 10, 2m)), T0, Ct));
        await Act(s => s.OnPackCompleteAsync(PackOf(902, 1, (7, "L-001", 10, 2m)), T0, Ct));

        await Act(s => s.OnOutboundBinWeighedAsync(Out, "BIN-A", 1, 100m, T0, Ct));
        await Act(s => s.OnOutboundBinWeighedAsync(Out, "BIN-B", 1, 100m, T0, Ct));

        var linked = await Query(db => db.OutboundBins
            .OrderBy(b => b.Id)
            .Select(b => new { b.BinCode, PackId = b.Pack!.SizerPackId })
            .ToListAsync(Ct));
        Assert.Equal("BIN-A", linked[0].BinCode);
        Assert.Equal(900, linked[0].PackId);
        Assert.Equal(902, linked[1].PackId);
    }

    [Fact]
    public async Task Bin_without_weight_is_linked_but_not_sent()
    {
        await Act(s => s.OnPackCompleteAsync(PackOf(900, 1, (7, "L-001", 10, 2m)), T0, Ct));

        await Act(s => s.OnOutboundBinWeighedAsync(Out, "BIN-1", 1, null, T0, Ct));

        var bin = await Query(db => db.OutboundBins.SingleAsync(Ct));
        Assert.NotNull(bin.PackId);
        Assert.Null(bin.ErpQueuedAt);
        Assert.Equal(0, await Query(db => db.Outbox.CountAsync(Ct)));
    }

    [Fact]
    public async Task Erp_payload_uses_the_str_lot_code_when_the_batch_is_known()
    {
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Register("L-001");
        await Read("L-001");
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        await Act(s => s.OnPackCompleteAsync(PackOf(900, 1, (lot.SizerBatchId!.Value, "nombre-en-sizer", 10, 2m)), T0, Ct));

        await Act(s => s.OnOutboundBinWeighedAsync(Out, "BIN-1", 1, 100m, T0, Ct));

        var message = await Query(db => db.Outbox.SingleAsync(Ct));
        Assert.Contains("\"lotCode\":\"L-001\"", message.Payload);
        Assert.DoesNotContain("nombre-en-sizer", message.Payload);
    }
}
