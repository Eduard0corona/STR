using Microsoft.EntityFrameworkCore;
using Str.Application.Traceability;
using Str.Domain.Traceability;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Queries;

namespace Str.Tests;

/// <summary>
/// Consultas de trazabilidad sobre datos que arma TraceabilityService, igual que en la línea: lecturas y pesos de
/// entrada, packs del Sizer y bins de salida.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class TraceabilityQueriesTests(PostgresFixture pg) : IAsyncLifetime
{
    private const string In = "recepcion";
    private const string Out = "salida";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeSizerGateway _sizer = new();
    // Un ERP de verdad: con el destino por omisión, el log, ningún bin cuenta como enviado.
    private TraceabilityOptions _options = new() { ErpDestination = "sap" };

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Act(Func<TraceabilityService, Task> action)
    {
        await using var db = pg.CreateContext();
        await action(new TraceabilityService(db, new EfOutbox(db), _sizer, new RecordingNotifier(), _options));
        await db.SaveChangesAsync(Ct);
    }

    private async Task<T> Query<T>(Func<TraceabilityQueries, Task<T>> query)
    {
        await using var db = pg.CreateContext();
        return await query(new TraceabilityQueries(db));
    }

    private Task Lot(string code) => Act(s => s.RegisterLotAsync(code, T0, Ct));

    private async Task InboundBin(string code, decimal? kg, int minute = 0)
    {
        await Act(s => s.OnLotCodeReadAsync(In, code, T0.AddMinutes(minute), Ct));
        if (kg is { } w) await Act(s => s.OnInboundBinWeighedAsync(In, w, T0.AddMinutes(minute), $"{In}:peso-{Guid.NewGuid()}", Ct));
    }

    private Task Pack(long packId, int outlet, params (int BatchId, string Name, int Count, decimal Kg)[] lots) =>
        Act(s => s.OnPackCompleteAsync(new PackCompleted("guid-1", packId, outlet, $"BF{outlet}", "Producto",
            lots.Sum(l => l.Count), lots.Sum(l => l.Kg),
            lots.Select(l => new PackLotData(l.BatchId, l.Name, l.Count, l.Kg)).ToList()), T0, Ct));

    private Task OutboundBin(string code, int outlet, decimal? kg, int minute = 30) =>
        Act(s => s.OnOutboundBinWeighedAsync(Out, code, outlet, kg, T0.AddMinutes(minute), Ct));

    private async Task MarkAllSent()
    {
        await using var db = pg.CreateContext();
        await db.Database.ExecuteSqlRawAsync("UPDATE outbox_messages SET processed_at = now()", Ct);
    }

    // ---------- Desde un bin de salida ----------

    [Fact]
    public async Task Outbound_bin_shows_its_pack_its_lot_the_lot_inbound_bins_and_the_erp_status()
    {
        await Lot("L-001");
        await InboundBin("L-001", 400m, 0);
        await InboundBin("L-001", 410m, 1);
        await Pack(900, 1, (7, "L-001", 1800, 380m));
        await OutboundBin("BIN-1", 1, 381.2m);

        var bin = Assert.Single(await Query(q => q.OutboundBinAsync(" BIN-1 ", Ct)));

        Assert.Equal(900, bin.Pack!.SizerPackId);
        Assert.Equal(381.2m, bin.NetWeightKg);
        Assert.Equal(ErpState.Queued, bin.Erp.State);
        var lot = Assert.Single(bin.Lots);
        Assert.Equal("L-001", lot.LotCode);
        Assert.Equal(LotStatus.Active, lot.LotStatus);
        Assert.Equal((1800, 380m), (lot.FruitCount, lot.WeightKg));
        Assert.Equal(2, lot.Inbound.Count);
        Assert.Equal(810m, lot.Inbound.NetWeightKg);

        await MarkAllSent();
        bin = Assert.Single(await Query(q => q.OutboundBinAsync("BIN-1", Ct)));
        Assert.Equal(ErpState.Sent, bin.Erp.State);
        Assert.NotNull(bin.Erp.SentAt);
    }

    [Fact]
    public async Task Outbound_bin_from_a_pack_with_two_lots_lists_both_heaviest_first()
    {
        await Lot("L-001");
        await Lot("L-002");
        await InboundBin("L-001", 400m, 0);
        await InboundBin("L-002", 300m, 1);
        await Pack(900, 1, (7, "L-002", 600, 130m), (8, "L-001", 1200, 250m));
        await OutboundBin("BIN-A", 1, 381m);

        var bin = Assert.Single(await Query(q => q.OutboundBinAsync("BIN-A", Ct)));

        Assert.Equal(new[] { "L-001", "L-002" }, bin.Lots.Select(l => l.LotCode));
        Assert.Equal(new[] { 400m, 300m }, bin.Lots.Select(l => l.Inbound.NetWeightKg));
    }

    [Fact]
    public async Task Outbound_bin_without_pack_or_without_weight_says_why_it_was_not_sent()
    {
        await OutboundBin("SIN-PACK", 1, 380m);
        await Pack(901, 2, (7, "L-001", 10, 2m));
        await OutboundBin("SIN-PESO", 2, null);

        var noPack = Assert.Single(await Query(q => q.OutboundBinAsync("SIN-PACK", Ct)));
        var noWeight = Assert.Single(await Query(q => q.OutboundBinAsync("SIN-PESO", Ct)));

        Assert.Equal(ErpState.NoPack, noPack.Erp.State);
        Assert.Null(noPack.Pack);
        Assert.Empty(noPack.Lots);
        Assert.Equal(ErpState.NoWeight, noWeight.Erp.State);
        Assert.NotNull(noWeight.Pack);
    }

    [Fact]
    public async Task A_reused_bin_code_returns_every_bin_newest_first()
    {
        await Pack(900, 1, (7, "L-001", 10, 2m));
        await OutboundBin("BIN-1", 1, 100m, 30);
        await Pack(901, 1, (7, "L-001", 10, 2m));
        await OutboundBin("BIN-1", 1, 200m, 60);

        var bins = await Query(q => q.OutboundBinAsync("BIN-1", Ct));

        Assert.Equal(new[] { 901L, 900L }, bins.Select(b => b.Pack!.SizerPackId));
    }

    [Fact]
    public async Task Unknown_codes_return_nothing()
    {
        Assert.Empty(await Query(q => q.OutboundBinAsync("NO-EXISTE", Ct)));
        Assert.Null(await Query(q => q.LotAsync("NO-EXISTE", Ct)));
    }

    // ---------- Desde un lote ----------

    [Fact]
    public async Task Lot_shows_its_inbound_bins_the_part_of_each_pack_that_is_its_own_and_where_it_went()
    {
        await Lot("L-001");
        await Lot("L-002");
        await InboundBin("L-002", 300m, 0);
        await InboundBin("L-002", 310m, 1);
        await Pack(900, 1, (7, "L-001", 1200, 250m), (8, "L-002", 600, 130m));
        await Pack(901, 2, (8, "L-002", 500, 100m));
        await Pack(902, 3, (7, "L-001", 100, 20m));
        await OutboundBin("BIN-A", 1, 381m);
        await OutboundBin("BIN-B", 2, 101m);

        var trace = await Query(q => q.LotAsync("L-002", Ct));

        Assert.NotNull(trace!.Lot);
        Assert.Equal(2, trace.Inbound.Count);
        Assert.Equal(new[] { 900L, 901L }, trace.Packs.Select(p => p.Pack.SizerPackId));
        Assert.Equal(new[] { 130m, 100m }, trace.Packs.Select(p => p.WeightKgFromLot));
        Assert.Equal(new[] { "BIN-A", "BIN-B" }, trace.Packs.Select(p => p.OutboundBin!.BinCode));
        Assert.Equal(new LotTotals(610m, 230m, 2, 0), trace.Totals);

        var first = await Query(q => q.LotAsync("L-001", Ct));
        Assert.Equal(new[] { 900L, 902L }, first!.Packs.Select(p => p.Pack.SizerPackId));
        Assert.Null(first.Packs[1].OutboundBin);
        Assert.Equal(1, first.Totals.OutboundBins);

        await MarkAllSent();
        trace = await Query(q => q.LotAsync("L-002", Ct));
        Assert.Equal(2, trace!.Totals.SentToErp);
    }

    [Fact]
    public async Task What_entered_a_lot_leaves_out_bins_in_review_or_rejected_even_with_their_weight()
    {
        // Con el contrato v1 el peso queda en su bin esté como esté: el de un bin que el panel rechazó o que sigue en
        // revisión no es fruta que entró al lote.
        // Un bin leído antes de registrar el lote queda en revisión; el panel lo libera después (Released).
        await Act(s => s.OnLotCodeReadAsync(In, "L-001", T0.AddMinutes(-5), "8", Ct));
        await Act(s => s.OnInboundWeightForReadAsync(In, "8", 150m, T0.AddMinutes(-5), "v1:recepcion:9", Ct));
        await Lot("L-001");
        await Act(s => s.OnOperatorDecisionAsync(In, "8", released: true, null, T0.AddMinutes(-4), "v1:recepcion:10", Ct));
        // Uno que llegó del CSV del PLC: el operador lo dejó pasar con STR caído (ReleasedFromCsv).
        await Act(s => s.OnLotCodeReadAsync(In, "L-001", T0.AddMinutes(-3), "11", resentFromCsv: true, Ct));
        await Act(s => s.OnInboundWeightForReadAsync(In, "11", 120m, T0.AddMinutes(-3), "v1:recepcion:12", Ct));
        await Act(s => s.OnLotCodeReadAsync(In, "L-001", T0, "1", Ct));
        await Act(s => s.OnInboundWeightForReadAsync(In, "1", 400m, T0, "v1:recepcion:2", Ct));
        await Act(s => s.OnLotCodeReadAsync(In, "L-001", T0.AddMinutes(1), "3", Ct));
        await Act(s => s.OnInboundWeightForReadAsync(In, "3", 300m, T0.AddMinutes(1), "v1:recepcion:4", Ct));
        await Act(s => s.OnOperatorDecisionAsync(In, "3", released: false, null, T0.AddMinutes(1), "v1:recepcion:5", Ct));
        await Act(s => s.OnLotCodeReadAsync(In, "L-001", T0.AddMinutes(2), "6", Ct));
        await Act(s => s.OnInboundWeightForReadAsync(In, "6", 200m, T0.AddMinutes(2), "v1:recepcion:7", Ct));
        await using (var db = pg.CreateContext())
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE inbound_bins SET status = 'PendingReview', lot_id = NULL, review_reason = 'Lote ya cerrado' WHERE request_id = '6'", Ct);

        var trace = await Query(q => q.LotAsync("L-001", Ct));

        // Cuentan el validado, el liberado y el del CSV; no el rechazado ni el que sigue en revisión.
        Assert.Equal(5, trace!.Inbound.Count);
        Assert.Equal(3, trace.Inbound.EnteredCount);
        Assert.Equal(670m, trace.Inbound.NetWeightKg);
        Assert.Equal(670m, trace.Totals.InboundKg);
        Assert.Equal(5, trace.Inbound.Bins.Count);
        Assert.Equal(
            new[] { InboundBinStatus.Released, InboundBinStatus.ReleasedFromCsv, InboundBinStatus.Validated, InboundBinStatus.Rejected, InboundBinStatus.PendingReview },
            trace.Inbound.Bins.Select(b => b.Status));
    }

    [Fact]
    public async Task A_pack_is_attributed_to_a_lot_with_the_same_rule_as_the_erp_payload()
    {
        // El id del lote en el Sizer gana aunque el nombre que manda el Sizer sea el de otro lote de STR.
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Lot("L-001");
        await Lot("L-002");
        await InboundBin("L-001", 400m);
        int sizerBatchId;
        await using (var db = pg.CreateContext())
            sizerBatchId = (await db.Lots.SingleAsync(l => l.Code == "L-001", Ct)).SizerBatchId!.Value;
        await Pack(900, 1, (sizerBatchId, "L-002", 10, 2m));
        await OutboundBin("BIN-1", 1, 100m);

        var bin = Assert.Single(await Query(q => q.OutboundBinAsync("BIN-1", Ct)));
        var first = await Query(q => q.LotAsync("L-001", Ct));
        var second = await Query(q => q.LotAsync("L-002", Ct));
        string payload;
        await using (var db = pg.CreateContext()) payload = (await db.Outbox.SingleAsync(Ct)).Payload;

        Assert.Contains("\"lotCode\":\"L-001\"", payload);
        Assert.Equal("L-001", Assert.Single(bin.Lots).LotCode);
        Assert.Equal(900, Assert.Single(first!.Packs).Pack.SizerPackId);
        Assert.Empty(second!.Packs);
    }

    [Fact]
    public async Task Parts_of_a_pack_that_fall_in_the_same_lot_are_shown_as_one()
    {
        // Con la bandera apagada los lotes se reconocen por nombre: dos lotes del Sizer con el mismo nombre son el
        // mismo lote de STR, y sus partes del pack se suman.
        await Lot("L-001");
        await Pack(900, 1, (7, "L-001", 100, 20m), (9, "L-002", 10, 2m), (8, "L-001", 50, 10m));
        await OutboundBin("BIN-1", 1, 32m);

        var bin = Assert.Single(await Query(q => q.OutboundBinAsync("BIN-1", Ct)));
        var trace = await Query(q => q.LotAsync("L-001", Ct));

        Assert.Equal(new[] { "L-001", "L-002" }, bin.Lots.Select(l => l.LotCode));
        Assert.Equal((150, 30m), (bin.Lots[0].FruitCount, bin.Lots[0].WeightKg));
        Assert.Equal((150, 30m), (Assert.Single(trace!.Packs).FruitCountFromLot, trace.Packs[0].WeightKgFromLot));
    }

    // ---------- Para el dashboard ----------

    [Fact]
    public async Task Recent_outbound_bins_come_newest_first_with_the_same_erp_state_as_the_bin_query()
    {
        await Pack(900, 1, (7, "L-001", 10, 2m));
        await OutboundBin("CON-PACK", 1, 100m, 30);
        await OutboundBin("SIN-PACK", 2, 100m, 31);
        await Pack(901, 3, (7, "L-001", 10, 2m));
        await OutboundBin("SIN-PESO", 3, null, 32);

        var bins = await Query(q => q.RecentOutboundBinsAsync(10, Ct));

        Assert.Equal(new[] { "SIN-PESO", "SIN-PACK", "CON-PACK" }, bins.Select(b => b.BinCode));
        Assert.Equal(new[] { ErpState.NoWeight, ErpState.NoPack, ErpState.Queued }, bins.Select(b => b.Erp.State));
        Assert.Null(bins[1].PackId);

        await MarkAllSent();
        var sent = (await Query(q => q.RecentOutboundBinsAsync(10, Ct)))[2];
        Assert.Equal(ErpState.Sent, sent.Erp.State);
        Assert.NotNull(sent.Erp.SentAt);

        Assert.Equal(new[] { "SIN-PESO", "SIN-PACK" }, (await Query(q => q.RecentOutboundBinsAsync(2, Ct))).Select(b => b.BinCode));
    }

    [Fact]
    public async Task Pending_review_lists_every_read_in_review_oldest_first_however_many_reads_came_after()
    {
        await Lot("L-001");
        await InboundBin("EXTERNO-1", null, 0);
        await InboundBin("EXTERNO-2", null, 1);
        await InboundBin("EXTERNO-3", null, 2);
        for (var i = 0; i < 35; i++) await InboundBin("L-001", null, 10 + i);
        long released, rejected;
        await using (var db = pg.CreateContext())
        {
            released = (await db.InboundBins.SingleAsync(b => b.LotCode == "EXTERNO-2", Ct)).Id;
            rejected = (await db.InboundBins.SingleAsync(b => b.LotCode == "EXTERNO-3", Ct)).Id;
        }
        await Act(s => s.ReleaseInboundBinAsync(released, "operador", T0, Ct));
        await Act(s => s.RejectInboundBinAsync(rejected, "operador", T0, Ct));
        await InboundBin("EXTERNO-4", null, 60);
        await InboundBin("EXTERNO-5", null, 61);

        var all = await Query(q => q.PendingReviewAsync(10, Ct));
        var first = await Query(q => q.PendingReviewAsync(2, Ct));

        Assert.Equal(3, all.Total);
        Assert.Equal(new[] { "EXTERNO-1", "EXTERNO-4", "EXTERNO-5" }, all.Bins.Select(b => b.LotCode));
        Assert.All(all.Bins, b => Assert.Equal(InboundBinStatus.PendingReview, b.Status));
        Assert.Equal(3, first.Total);
        Assert.Equal(new[] { "EXTERNO-1", "EXTERNO-4" }, first.Bins.Select(b => b.LotCode));
    }

    [Fact]
    public async Task Pending_review_says_how_the_lot_is_now_and_not_when_the_bin_was_read()
    {
        await InboundBin("L-NUEVO", null, 0);
        await InboundBin("L-FALTA", null, 1);
        await InboundBin("", null, 2);
        // Un supervisor registra el lote con el bin ya detenido: el motivo se queda, pero ya se puede liberar.
        await Lot("L-NUEVO");
        await Lot("L-VIEJO");
        await using (var db = pg.CreateContext())
        {
            var lot = await db.Lots.SingleAsync(l => l.Code == "L-VIEJO", Ct);
            lot.Activate(null, T0);
            lot.Close(T0);
            await db.SaveChangesAsync(Ct);
        }
        await InboundBin("L-VIEJO", null, 3);

        var pending = await Query(q => q.PendingReviewAsync(10, Ct));

        Assert.Equal(
            new (string, string?, LotStatus?)[]
            {
                ("L-NUEVO", "Lote no registrado", LotStatus.Pending), ("L-FALTA", "Lote no registrado", null),
                ("", "Código vacío", null), ("L-VIEJO", "Lote ya cerrado", LotStatus.Closed),
            },
            pending.Bins.Select(b => (b.LotCode, b.ReviewReason, b.LotStatus)));
    }

    [Fact]
    public async Task Inbound_bins_carry_the_plc_request_id_when_the_v1_contract_sent_it()
    {
        // Con el requestId, el mecatrónico ubica en su log o en su CSV el bin que ve en el dashboard.
        await Lot("L-001");
        await Act(s => s.OnLotCodeReadAsync(In, "L-001", T0, "R-000123", Ct));
        await Act(s => s.OnLotCodeReadAsync(In, "EXTERNO", T0.AddMinutes(1), "R-000124", Ct));
        await InboundBin("L-001", null, 2); // contrato provisional: sin requestId

        var trace = await Query(q => q.LotAsync("L-001", Ct));
        var pending = await Query(q => q.PendingReviewAsync(10, Ct));

        Assert.Equal(new[] { "R-000123", null }, trace!.Inbound.Bins.Select(b => b.RequestId));
        Assert.Equal("R-000124", Assert.Single(pending.Bins).RequestId);
    }

    // ---------- El resumen del día ----------

    private static readonly DateTimeOffset Midnight = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    private Task<DaySummary> Day(DateTimeOffset from, int maxLots = 50) => Query(q => q.DayAsync(from, from.AddDays(1), maxLots, Ct));

    [Fact]
    public async Task A_day_counts_only_the_fruit_that_entered_the_line()
    {
        await Lot("L-001");
        await InboundBin("L-001", 400m, 0);
        await InboundBin("L-001", null, 1);
        // En revisión: está en la base con su peso, pero sigue detenido. Los demás estados, en la prueba de abajo.
        await Act(s => s.OnLotCodeReadAsync(In, "EXTERNO", T0.AddMinutes(2), "R-1", Ct));
        await Act(s => s.OnInboundWeightForReadAsync(In, "R-1", 999m, T0.AddMinutes(2), $"{In}:peso-r1", Ct));
        await Pack(900, 1, (7, "L-001", 1800, 380.125m));
        await OutboundBin("BIN-1", 1, 381.2m);
        await OutboundBin("SIN-PACK", 2, 380m);

        var day = await Day(Midnight);

        Assert.Equal((2, 400m, 1), (day.InboundBins, day.InboundKg, day.InboundWithoutWeight));
        Assert.Equal((1, 380.125m), (day.Packs, day.PackedKg));
        Assert.Equal((2, 0), (day.OutboundBins, day.SentToErp));
        Assert.Equal("L-001", Assert.Single(day.Lots).Code);

        await MarkAllSent();
        // El bin sin pack no se manda al ERP, así que no cuenta como enviado.
        Assert.Equal(1, (await Day(Midnight)).SentToErp);
    }

    [Fact]
    public async Task A_day_adds_each_bin_by_its_state()
    {
        // Un peso distinto por estado: el total dice cuáles sumaron. Todos guardan su peso, también el que no entró.
        var weights = new Dictionary<InboundBinStatus, decimal>
        {
            [InboundBinStatus.Validated] = 1m, [InboundBinStatus.Released] = 10m, [InboundBinStatus.ReleasedFromCsv] = 100m,
            [InboundBinStatus.PendingReview] = 1000m, [InboundBinStatus.Rejected] = 10000m,
        };
        Assert.Equal(Enum.GetValues<InboundBinStatus>().Order(), weights.Keys.Order());
        await using (var db = pg.CreateContext())
        {
            var lot = new Lot("L-001", T0);
            foreach (var (status, kg) in weights)
            {
                var id = $"R-{status}";
                var bin = status switch
                {
                    InboundBinStatus.Validated => Domain.Traceability.InboundBin.Validated(In, lot, T0, id),
                    InboundBinStatus.ReleasedFromCsv => Domain.Traceability.InboundBin.ReleasedFromCsv(In, "L-001", lot, null, T0, id),
                    _ => Domain.Traceability.InboundBin.NeedsReview(In, "L-001", "Lote no registrado", T0, id),
                };
                if (status == InboundBinStatus.Released) bin.Release(lot, "operador", T0);
                if (status == InboundBinStatus.Rejected) bin.Reject("operador", T0);
                bin.SetOwnWeight(kg, T0);
                Assert.Equal(status, bin.Status);
                db.InboundBins.Add(bin);
            }
            await db.SaveChangesAsync(Ct);
        }

        var day = await Day(Midnight);

        Assert.Equal((3, 111m, 0), (day.InboundBins, day.InboundKg, day.InboundWithoutWeight));
        Assert.Equal(111m, Assert.Single(day.Lots).Totals.InboundKg);
    }

    [Fact]
    public async Task A_day_starts_and_ends_where_the_caller_says()
    {
        // La lectura, el pack y el bin de salida, los tres a la hora T0.
        await Lot("L-001");
        await InboundBin("L-001", 100m, 0);
        await Pack(900, 1, (7, "L-001", 1800, 95m));
        await OutboundBin("BIN-1", 1, 96m, minute: 0);
        await MarkAllSent();
        static (int, int, decimal, int, int, int) Counts(DaySummary d) =>
            (d.InboundBins, d.Packs, d.PackedKg, d.OutboundBins, d.SentToErp, d.LotCount);
        var all = (1, 1, 95m, 1, 1, 1);
        var none = (0, 0, 0m, 0, 0, 0);

        // [from, to): lo que cae justo al empezar cuenta, y lo que cae justo al terminar es del día siguiente.
        Assert.Equal(all, Counts(await Day(T0)));
        Assert.Equal(none, Counts(await Day(T0.AddDays(-1))));
        Assert.Equal(none, Counts(await Day(T0.AddMinutes(1))));
    }

    [Fact]
    public async Task A_sizer_lot_with_spaces_in_its_name_is_shown_and_a_blank_one_is_not_a_lot()
    {
        await Pack(900, 1, (99, "L-050 ", 1800, 380m));
        await Pack(901, 1, (98, "  ", 100, 20m));
        // Un «No read» del CSV, también sin código: no se junta con el lote en blanco.
        await Act(s => s.OnLotCodeReadAsync(In, "", T0, "R-1", resentFromCsv: true, Ct));

        var day = await Day(Midnight);

        // Los kilos de los dos packs suman en el día; el único lote que se cuenta es el que se muestra.
        Assert.Equal((400m, 1), (day.PackedKg, day.LotCount));
        var lot = Assert.Single(day.Lots);
        Assert.Equal(("L-050 ", 380m, 0m), (lot.Code, lot.Totals.PackedKg, lot.Totals.InboundKg));
    }

    [Fact]
    public async Task After_connecting_the_erp_the_bins_that_only_went_to_the_log_do_not_count_as_sent()
    {
        _options = new TraceabilityOptions();
        await Lot("L-001");
        await InboundBin("L-001", 800m, 0);
        await Pack(900, 1, (7, "L-001", 1800, 380m));
        await OutboundBin("BIN-LOG", 1, 381m);
        // Ese mismo día la planta conecta el ERP: el siguiente bin ya se manda ahí.
        _options = new TraceabilityOptions { ErpDestination = "sap" };
        await Pack(901, 1, (7, "L-001", 1800, 380m));
        await OutboundBin("BIN-SAP", 1, 382m);
        await MarkAllSent();

        var day = await Day(Midnight);

        Assert.Equal((2, 1), (day.OutboundBins, day.SentToErp));
        // También en el lote: si no, diría «Todo en el ERP».
        Assert.Equal((2, 1), (Assert.Single(day.Lots).Totals.OutboundBins, day.Lots[0].Totals.SentToErp));
        // Trazabilidad y Operación dicen lo mismo de cada bin.
        var log = Assert.Single(await Query(q => q.OutboundBinAsync("BIN-LOG", Ct))).Erp;
        var sap = Assert.Single(await Query(q => q.OutboundBinAsync("BIN-SAP", Ct))).Erp;
        Assert.Equal(new ErpStatus(ErpState.LogOnly, 0, null, null), log);
        Assert.Equal(ErpState.Sent, sap.State);
        Assert.Equal(1, (await Query(q => q.LotAsync("L-001", Ct)))!.Totals.SentToErp);
        Assert.Equal(
            new[] { ("BIN-SAP", ErpState.Sent), ("BIN-LOG", ErpState.LogOnly) },
            (await Query(q => q.RecentOutboundBinsAsync(10, Ct))).Select(b => (b.BinCode, b.Erp.State)));
    }

    [Fact]
    public async Task A_day_says_when_str_was_not_running_in_it()
    {
        await using (var db = pg.CreateContext())
        {
            db.ServiceRuns.AddRange(
                new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddDays(-2), LastSeenAt = T0.AddMinutes(10) },
                new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddMinutes(25), LastSeenAt = T0.AddDays(2) });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(new Downtime(T0.AddMinutes(10), T0.AddMinutes(25), Clean: false), Assert.Single((await Day(Midnight)).Downtime));
        Assert.Empty((await Day(Midnight.AddDays(-1))).Downtime);
        Assert.Empty((await Day(Midnight.AddDays(1))).Downtime);
    }

    [Fact]
    public async Task A_bin_without_code_adds_to_the_day_but_it_is_not_a_lot()
    {
        // «No read» que el operador dejó pasar con STR caído, y que el PLC reenvió desde su CSV.
        await Act(s => s.OnLotCodeReadAsync(In, "", T0, "R-1", resentFromCsv: true, Ct));
        await Act(s => s.OnInboundWeightForReadAsync(In, "R-1", 400m, T0, $"{In}:peso-r1", Ct));

        var day = await Day(Midnight);

        Assert.Equal((1, 400m, 0), (day.InboundBins, day.InboundKg, day.LotCount));
        Assert.Empty(day.Lots);
    }

    [Fact]
    public async Task A_pack_goes_to_the_lot_with_its_sizer_id_even_if_the_sizer_has_another_name()
    {
        // La regla del envío al ERP y de Trazabilidad: primero el id del lote en el Sizer, y solo si no, el nombre.
        await using (var db = pg.CreateContext())
        {
            var lot = new Lot("L-001", T0);
            lot.Activate(7, T0);
            db.Lots.Add(lot);
            await db.SaveChangesAsync(Ct);
        }
        await Pack(900, 1, (7, "OTRO-NOMBRE", 1800, 380m));

        var lotOfDay = Assert.Single((await Day(Midnight)).Lots);

        Assert.Equal(("L-001", 380m), (lotOfDay.Code, lotOfDay.Totals.PackedKg));
    }

    [Fact]
    public async Task A_day_is_the_day_of_the_plant_and_not_of_utc()
    {
        await Lot("L-001");
        // Las 3:00 UTC del 3 de diciembre son las 20:00 del 2 en la planta (-07:00). Con la hora de la planta tomada como
        // UTC, este bin caería en el día equivocado.
        await InboundBin("L-001", 100m, -5 * 60);
        static DateTimeOffset Plant(int day) => new(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(-7));

        Assert.Equal(1, (await Day(Plant(2))).InboundBins);
        Assert.Equal(0, (await Day(Plant(3))).InboundBins);
    }

    [Fact]
    public async Task A_lot_that_entered_yesterday_and_is_packed_today_goes_with_its_whole_total()
    {
        await Lot("L-001");
        await InboundBin("L-001", 400m, -24 * 60);
        await Pack(900, 1, (7, "L-001", 1800, 380m));

        var day = await Day(Midnight);

        // Hoy no entró nada, pero el lote sí tuvo actividad: se compara con lo que entró ayer.
        Assert.Equal((0, 0m, 380m), (day.InboundBins, day.InboundKg, day.PackedKg));
        var lot = Assert.Single(day.Lots);
        Assert.Equal((400m, 380m), (lot.Totals.InboundKg, lot.Totals.PackedKg));
        Assert.Equal((await Query(q => q.LotAsync("L-001", Ct)))!.Totals, lot.Totals);
    }

    [Fact]
    public async Task The_lots_of_a_day_go_active_first_then_the_most_recent_and_the_limit_keeps_the_first_ones()
    {
        // El orden esperado no es el de inserción ni el de las fechas solas: el lote activo es el de actividad más vieja y
        // el último que se lee.
        await Lot("L-VIEJO");
        await Lot("L-RECIENTE");
        await Lot("L-ACTIVO");
        await InboundBin("L-VIEJO", 100m, 1);
        await InboundBin("L-RECIENTE", 100m, 5);
        await InboundBin("L-ACTIVO", 100m, -5);
        await Pack(900, 1, (99, "NO-REGISTRADO", 10, 5m)); // a la hora T0
        await using (var db = pg.CreateContext())
        {
            foreach (var lot in await db.Lots.Where(l => l.Code != "L-ACTIVO").ToListAsync(Ct)) lot.Close(T0.AddMinutes(6));
            await db.SaveChangesAsync(Ct);
        }

        var day = await Day(Midnight);
        var two = await Day(Midnight, maxLots: 2);

        Assert.Equal(
            new (string, LotStatus?)[]
            {
                ("L-ACTIVO", LotStatus.Active), ("L-RECIENTE", LotStatus.Closed), ("L-VIEJO", LotStatus.Closed),
                ("NO-REGISTRADO", null),
            },
            day.Lots.Select(l => (l.Code, l.Status)));
        Assert.Equal(4, two.LotCount);
        Assert.Equal(["L-ACTIVO", "L-RECIENTE"], two.Lots.Select(l => l.Code));
    }

    [Fact]
    public async Task Active_lots_include_a_running_lot_older_than_the_recent_ones()
    {
        await Lot("L-001");
        await InboundBin("L-001", null, 0);
        for (var i = 2; i <= 25; i++) await Lot($"L-{i:000}");
        await InboundBin("L-025", null, 5);

        var active = await Query(q => q.ActiveLotsAsync(Ct));

        Assert.Equal(new[] { "L-001", "L-025" }, active.Select(l => l.Code));
        Assert.All(active, l => Assert.Equal(LotStatus.Active, l.Status));
    }

    [Fact]
    public async Task Active_lots_leave_out_a_lot_closed_by_a_batch_change_and_pending_lots()
    {
        // Con la bandera encendida cada lote queda con su id en el Sizer, y el BatchChange de uno cierra a los demás
        // activos, como en la línea.
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Lot("L-001");
        await Lot("L-002");
        await Lot("L-003");
        await InboundBin("L-001", null, 0);
        await InboundBin("L-002", null, 1);
        int second;
        await using (var db = pg.CreateContext())
            second = (await db.Lots.SingleAsync(l => l.Code == "L-002", Ct)).SizerBatchId!.Value;
        await Act(s => s.OnBatchChangedAsync(second, null, T0.AddMinutes(2), Ct));

        var active = await Query(q => q.ActiveLotsAsync(Ct));

        Assert.Equal("L-002", Assert.Single(active).Code);
        await using (var db = pg.CreateContext())
        {
            var statuses = await db.Lots.OrderBy(l => l.Code).Select(l => l.Status).ToListAsync(Ct);
            Assert.Equal(new[] { LotStatus.Closed, LotStatus.Active, LotStatus.Pending }, statuses);
        }
    }

    /// <summary>
    /// STR se cae con el último latido a los 10 min, vuelve a los 25, se detiene a los 120 y vuelve a los 180: dos huecos,
    /// uno con el lote en la línea y otro después.
    /// </summary>
    private async Task RunsWithTwoGaps()
    {
        await using var db = pg.CreateContext();
        db.ServiceRuns.AddRange(
            new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddHours(-1), LastSeenAt = T0.AddMinutes(10) },
            new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddMinutes(25), LastSeenAt = T0.AddMinutes(120), StoppedAt = T0.AddMinutes(120) },
            new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddMinutes(180), LastSeenAt = T0.AddMinutes(200) });
        await db.SaveChangesAsync(Ct);
    }

    private static readonly Downtime WhileOnTheLine = new(T0.AddMinutes(10), T0.AddMinutes(25), Clean: false);

    [Fact]
    public async Task An_open_lot_shows_every_gap_since_it_was_registered()
    {
        await Lot("L-001");
        await InboundBin("L-001", 400m, 0);
        await RunsWithTwoGaps();

        var trace = await Query(q => q.LotAsync("L-001", Ct));

        Assert.Equal(
            new[] { WhileOnTheLine, new Downtime(T0.AddMinutes(120), T0.AddMinutes(180), Clean: true) },
            trace!.Downtime);
    }

    [Fact]
    public async Task A_closed_lot_does_not_show_gaps_after_it_was_closed()
    {
        // Con la bandera encendida los lotes tienen id en el Sizer, y el BatchChange de L-002 cierra a L-001 a los 60 min.
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Lot("L-001");
        await Lot("L-002");
        await InboundBin("L-001", 400m, 0);
        await InboundBin("L-002", 300m, 1);
        int second;
        await using (var db = pg.CreateContext())
            second = (await db.Lots.SingleAsync(l => l.Code == "L-002", Ct)).SizerBatchId!.Value;
        await Act(s => s.OnBatchChangedAsync(second, null, T0.AddMinutes(60), Ct));
        await RunsWithTwoGaps();

        var trace = await Query(q => q.LotAsync("L-001", Ct));

        Assert.Equal(LotStatus.Closed, trace!.Lot!.Status);
        Assert.Equal(WhileOnTheLine, Assert.Single(trace.Downtime));
    }

    [Fact]
    public async Task A_closed_lot_keeps_showing_gaps_while_its_fruit_is_still_being_packed()
    {
        // L-001 se cierra a los 60 min, pero su último pack llega a los 100: un hueco entre los dos sí le toca.
        _options = new TraceabilityOptions { ActivateBatchesInSizer = true };
        await Lot("L-001");
        await Lot("L-002");
        await InboundBin("L-001", 400m, 0);
        await InboundBin("L-002", 300m, 1);
        int first, second;
        await using (var db = pg.CreateContext())
        {
            first = (await db.Lots.SingleAsync(l => l.Code == "L-001", Ct)).SizerBatchId!.Value;
            second = (await db.Lots.SingleAsync(l => l.Code == "L-002", Ct)).SizerBatchId!.Value;
        }
        await Act(s => s.OnBatchChangedAsync(second, null, T0.AddMinutes(60), Ct));
        await Act(s => s.OnPackCompleteAsync(new PackCompleted("guid-1", 900, 1, "BF1", "Producto", 10, 2m,
            [new PackLotData(first, "L-001", 10, 2m)]), T0.AddMinutes(100), Ct));
        await using (var db = pg.CreateContext())
        {
            db.ServiceRuns.AddRange(
                new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddHours(-1), LastSeenAt = T0.AddMinutes(70), StoppedAt = T0.AddMinutes(70) },
                new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddMinutes(80), LastSeenAt = T0.AddMinutes(150), StoppedAt = T0.AddMinutes(150) },
                new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddMinutes(170), LastSeenAt = T0.AddMinutes(200) });
            await db.SaveChangesAsync(Ct);
        }

        var trace = await Query(q => q.LotAsync("L-001", Ct));

        Assert.Equal(new Downtime(T0.AddMinutes(70), T0.AddMinutes(80), Clean: true), Assert.Single(trace!.Downtime));
    }

    [Fact]
    public async Task A_lot_unknown_to_str_shows_only_the_gaps_until_the_last_time_it_was_seen()
    {
        await InboundBin("EXTERNO", null, 0);
        await InboundBin("EXTERNO", null, 50);
        await RunsWithTwoGaps();

        var trace = await Query(q => q.LotAsync("EXTERNO", Ct));

        Assert.Null(trace!.Lot);
        Assert.Equal(WhileOnTheLine, Assert.Single(trace.Downtime));
    }

    [Fact]
    public async Task A_lot_unknown_to_str_still_shows_its_reads_in_review_and_its_packs()
    {
        await InboundBin("EXTERNO", null, 0);
        await InboundBin("EXTERNO", null, 1);
        await Pack(900, 1, (55, "EXTERNO", 10, 2m));

        var trace = await Query(q => q.LotAsync("EXTERNO", Ct));

        Assert.Null(trace!.Lot);
        Assert.Equal(2, trace.Inbound.Count);
        Assert.All(trace.Inbound.Bins, b => Assert.Equal(InboundBinStatus.PendingReview, b.Status));
        Assert.Equal(900, Assert.Single(trace.Packs).Pack.SizerPackId);
    }
}
