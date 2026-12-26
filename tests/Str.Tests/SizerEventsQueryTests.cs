using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Infrastructure.Messaging;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// Panel «Eventos del Sizer»: lo que mandó el Sizer, leído del inbox real, con lo que STR hizo con cada evento.
/// Los payloads tienen la forma que se capturó en la prueba del simulador (3 de diciembre de 2026).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class SizerEventsQueryTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly TraceabilityOptions Options = new() { BinOutletIds = [1, 2, 3, 4] };

    // PTL1 (salida 4) con fruta de dos lotes.
    private const string PackTwoLots =
        """{"Id":776,"EventName":"PackComplete","EventTime":"2026-12-03T13:17:39.9263454-08:00","EventArgs":{"PackId":"2656436","BatchId":"2694","OutletId":"4","PackCount":"197","PackWeightDecigrams":"271594","OutletName":"PTL1","BatchGuid":"27209854-487b-4ca2-9cb0-b51500da82b5","BatchName":"L-PRUEBA","ProductName":"Desecho","BatchIds":"2693,2694","BatchNames":"2693,L-PRUEBA","FruitCounts":"177,20","FruitWeightsDecigrams":"243824,27770"}}""";

    // SPIL (salida 0): no llena bins.
    private const string PackSpill =
        """{"Id":1,"EventName":"PackComplete","EventTime":"2026-12-03T12:48:00.0341815-08:00","EventArgs":{"PackId":"2655663","BatchId":"2692","OutletId":"0","PackCount":"83","PackWeightDecigrams":"113081","OutletName":"SPIL","BatchGuid":"ff800531-1de5-f111-a84c-4c5262b4736d","BatchName":"2939","ProductName":"Spill","BatchIds":"2692","BatchNames":"2939","FruitCounts":"83","FruitWeightsDecigrams":"113081"}}""";

    private const string PackPending =
        """{"Id":2,"EventName":"PackComplete","EventTime":"2026-12-03T12:48:05-08:00","EventArgs":{"PackId":"2655664","BatchId":"2692","OutletId":"1","PackCount":"10","PackWeightDecigrams":"14000","OutletName":"BF1","BatchGuid":"ff800531-1de5-f111-a84c-4c5262b4736d","BatchName":"2939","ProductName":"Canica","BatchIds":"2692","BatchNames":"2939","FruitCounts":"10","FruitWeightsDecigrams":"14000"}}""";

    private const string BatchChange =
        """{"Id":2689,"EventName":"BatchChange","EventTime":"2026-12-03T13:17:35.7026573-08:00","EventArgs":{"BatchId":"2694","BatchGuid":"27209854-487b-4ca2-9cb0-b51500da82b5","Stage":"Weigh bridge"}}""";

    private const string Garbage = "esto no es un evento del Sizer";

    // Mismo PackId que PackTwoLots, de otro lote: el Sizer reinició su numeración de packs.
    private const string PackSameIdOtherBatch =
        """{"Id":900,"EventName":"PackComplete","EventTime":"2026-12-04T08:00:00.1000000-08:00","EventArgs":{"PackId":"2656436","BatchId":"2700","OutletId":"4","PackCount":"50","PackWeightDecigrams":"70000","OutletName":"PTL1","BatchGuid":"11111111-2222-3333-4444-555555555555","BatchName":"L-OTRO","ProductName":"Desecho","BatchIds":"2700","BatchNames":"L-OTRO","FruitCounts":"50","FruitWeightsDecigrams":"70000"}}""";

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Ingest(params string[] bodies)
    {
        await using var db = pg.CreateContext();
        var ingestor = new SizerEventIngestor(new EfInbox(db));
        foreach (var body in bodies) await ingestor.IngestAsync(body, Ct);
    }

    private async Task Sql(string sql)
    {
        await using var db = pg.CreateContext();
        await db.Database.ExecuteSqlRawAsync(sql, Ct);
    }

    /// <summary>Lo que hace el InboxProcessor con un PackComplete: el handler registra el pack y se marca procesado.</summary>
    private async Task Process(string packComplete)
    {
        await using var db = pg.CreateContext();
        var service = new TraceabilityService(db, new EfOutbox(db), new FakeSizerGateway(), new RecordingNotifier(), Options);
        await service.OnPackCompleteAsync(SizerPacks.ToPackCompleted(SizerEventParser.ParseSingle(packComplete)!), DateTimeOffset.UtcNow, Ct);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<IReadOnlyList<SizerEventView>> Latest(string? type = null, int limit = 50, TraceabilityOptions? options = null)
    {
        await using var db = pg.CreateContext();
        return await new SizerEventsQuery(new EfInbox(db), db, options ?? Options).LatestAsync(type, limit, Ct);
    }

    [Fact]
    public async Task Shows_each_event_newest_first_with_what_str_did_with_it()
    {
        await Ingest(PackSpill, PackPending, BatchChange, PackTwoLots, Garbage);
        await Process(PackTwoLots);
        await Sql("UPDATE inbox_messages SET processed_at = now() WHERE event_type IN ('BatchChange') OR message_key LIKE 'PackComplete:%:2656436' OR message_key LIKE 'PackComplete:%:2655663'");

        var events = await Latest();

        Assert.Equal(new[] { "unparsed", "PackComplete", "BatchChange", "PackComplete", "PackComplete" }, events.Select(e => e.EventType));
        var twoLots = events[1].Pack!;
        Assert.Equal(PackOutcome.Registered, twoLots.Outcome);
        Assert.Equal(("PTL1", 197, 27.1594m), (twoLots.OutletName, twoLots.FruitCount, twoLots.WeightKg));
        Assert.Equal(
            new[] { new PackLotData(2693, "2693", 177, 24.3824m), new PackLotData(2694, "L-PRUEBA", 20, 2.777m) },
            twoLots.Lots);
        Assert.Equal(PackOutcome.NotProcessedYet, events[3].Pack!.Outcome);
        Assert.Equal(PackOutcome.OutletWithoutBin, events[4].Pack!.Outcome);
    }

    [Fact]
    public async Task Every_sizer_event_tells_everyone_that_something_changed_even_if_it_touches_no_pack_or_lot()
    {
        // Un PackComplete de una salida sin bin y un BatchChange de un lote que STR no tiene no mandan su propio «changed»,
        // pero sí cambian los eventos en cola que ve Operación, que no recibe «sizerEvent» (solo Soporte y Admin).
        foreach (var (type, body) in new[] { ("PackComplete", PackSpill), ("BatchChange", BatchChange) })
        {
            await using var db = pg.CreateContext();
            var notifier = new RecordingNotifier();
            var handler = new SizerInboxHandler(
                new TraceabilityService(db, new EfOutbox(db), new FakeSizerGateway(), new RecordingNotifier(), Options), notifier);

            await handler.HandleAsync(new InboxItem(1, SizerInboxHandler.SourceName, "k", type, body, DateTimeOffset.UtcNow), Ct);

            Assert.Equal(new[] { "changed", "sizerEvent" }, notifier.Queued);
        }
    }

    [Fact]
    public async Task A_batch_event_shows_its_batch_and_stage_and_an_unparsed_body_shows_as_it_came()
    {
        await Ingest(BatchChange, Garbage);

        var events = await Latest();

        var garbage = events[0];
        Assert.Equal(Garbage, garbage.Payload);
        Assert.Null(garbage.Pack);
        Assert.Null(garbage.Batch);
        var batch = events[1];
        Assert.Null(batch.Pack);
        Assert.Equal(new SizerBatchView(2694, "27209854-487b-4ca2-9cb0-b51500da82b5", "Weigh bridge"), batch.Batch);
        Assert.Equal(2689, batch.SizerEventId);
        Assert.Equal("2026-12-03T13:17:35.7026573-08:00", batch.EventTime);
    }

    [Fact]
    public async Task The_state_follows_the_inbox()
    {
        await Ingest(PackSpill, PackPending, BatchChange, Garbage);
        await Sql("UPDATE inbox_messages SET processed_at = now() WHERE event_type = 'BatchChange'");
        await Sql("UPDATE inbox_messages SET attempts = 3, last_error = 'falló' WHERE message_key LIKE 'PackComplete:%:2655664'");
        await Sql("UPDATE inbox_messages SET attempts = 10, last_error = 'no se pudo' WHERE event_type = 'unparsed'");

        var states = (await Latest()).ToDictionary(e => e.SizerEventId ?? -1, e => e.State);

        Assert.Equal(InboxState.Abandoned, states[-1]);
        Assert.Equal(InboxState.Processed, states[2689]);
        Assert.Equal(InboxState.Retrying, states[2]);
        Assert.Equal(InboxState.Pending, states[1]);
    }

    [Fact]
    public async Task A_processed_pack_of_a_bin_outlet_that_did_not_become_a_pack_is_flagged()
    {
        // Trazabilidad perdida: se procesó, su salida llena bins y no quedó en packs. No debe verse como ignorado.
        await Ingest(PackPending, PackSpill);
        await Sql("UPDATE inbox_messages SET processed_at = now()");

        var events = await Latest();
        var allOutlets = await Latest(options: new TraceabilityOptions());

        Assert.Equal(PackOutcome.NotRegistered, events.Single(e => e.SizerEventId == 2).Pack!.Outcome);
        Assert.Equal(PackOutcome.OutletWithoutBin, events.Single(e => e.SizerEventId == 1).Pack!.Outcome);
        // Sin BinOutletIds cuentan todas las salidas, así que SPIL tampoco se ignora.
        Assert.Equal(PackOutcome.NotRegistered, allOutlets.Single(e => e.SizerEventId == 1).Pack!.Outcome);
    }

    [Fact]
    public async Task A_repeated_pack_id_from_another_batch_is_not_taken_as_registered()
    {
        await Ingest(PackTwoLots, PackSameIdOtherBatch);
        await Process(PackTwoLots);

        var events = await Latest();

        Assert.Equal(PackOutcome.Registered, events.Single(e => e.SizerEventId == 776).Pack!.Outcome);
        Assert.Equal(PackOutcome.NotProcessedYet, events.Single(e => e.SizerEventId == 900).Pack!.Outcome);
    }

    [Fact]
    public async Task Filters_by_type_and_respects_the_limit()
    {
        await Ingest(PackSpill, PackPending, BatchChange, PackTwoLots);

        Assert.Equal(new long?[] { 2689 }, (await Latest("BatchChange")).Select(e => e.SizerEventId));
        Assert.Equal(new long?[] { 776, 2689 }, (await Latest(limit: 2)).Select(e => e.SizerEventId));
        Assert.Equal(3, (await Latest("PackComplete")).Count);
    }
}
