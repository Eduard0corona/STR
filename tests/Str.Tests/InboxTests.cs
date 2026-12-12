using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Infrastructure.Messaging;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Tests;

[Collection(PostgresCollection.Name)]
public sealed class InboxTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Same_key_is_stored_once()
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);

        var first = await inbox.TryAddAsync("plc", "recepcion:1", "LotCodeRead", "{}", 1, Ct);
        var second = await inbox.TryAddAsync("plc", "recepcion:1", "LotCodeRead", "{}", 1, Ct);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(1, await db.Inbox.CountAsync(Ct));
    }

    [Fact]
    public async Task Same_key_from_another_source_is_a_different_message()
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);

        Assert.True(await inbox.TryAddAsync("plc", "k", "A", "{}", null, Ct));
        Assert.True(await inbox.TryAddAsync("sizer", "k", "A", "{}", null, Ct));
    }

    [Fact]
    public async Task Last_sequence_is_tracked_per_source_and_event_type()
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);
        await inbox.TryAddAsync("sizer", "a", "PackComplete", "{}", 5, Ct);
        await inbox.TryAddAsync("sizer", "b", "PackComplete", "{}", 9, Ct);
        await inbox.TryAddAsync("sizer", "c", "BatchChange", "{}", 30, Ct);

        Assert.Equal(9, await inbox.GetLastSequenceAsync("sizer", "PackComplete", Ct));
        Assert.Null(await inbox.GetLastSequenceAsync("sizer", "NoExiste", Ct));
    }

    [Fact]
    public async Task Last_sequence_is_the_last_received_not_the_highest()
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);
        // El origen reinició su numeración: después del 5000 llega el 3.
        await inbox.TryAddAsync("sizer", "antes", "BatchChange", "{}", 5000, Ct);
        await inbox.TryAddAsync("sizer", "despues", "BatchChange", "{}", 3, Ct);
        // Un mensaje sin consecutivo no mueve el cursor.
        await inbox.TryAddAsync("sizer", "sin-consecutivo", "BatchChange", "{}", null, Ct);

        Assert.Equal(3, await inbox.GetLastSequenceAsync("sizer", "BatchChange", Ct));
    }

    [Fact]
    public async Task The_recovery_cursor_starts_once_and_then_moves_with_each_save()
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);

        Assert.Null(await inbox.GetRecoveryCursorAsync("sizer", "PackComplete", Ct));
        Assert.True(await inbox.TryStartRecoveryCursorAsync("sizer", "PackComplete", 5, Ct));
        Assert.False(await inbox.TryStartRecoveryCursorAsync("sizer", "PackComplete", 9, Ct));
        Assert.Equal(5, (await inbox.GetRecoveryCursorAsync("sizer", "PackComplete", Ct))!.LastSequence);

        await inbox.SaveRecoveryCursorAsync("sizer", "PackComplete", 12, moveWatermark: false, Ct);

        Assert.Equal(12, (await inbox.GetRecoveryCursorAsync("sizer", "PackComplete", Ct))!.LastSequence);
        Assert.Null(await inbox.GetRecoveryCursorAsync("sizer", "BatchChange", Ct));
        Assert.Null(await inbox.GetRecoveryCursorAsync("plc", "PackComplete", Ct));
    }

    [Fact]
    public async Task Only_messages_received_after_saving_the_cursor_count_as_delivered()
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);
        await inbox.TryAddAsync("sizer", "antes", "PackComplete", "{}", 4, Ct);
        await inbox.SaveRecoveryCursorAsync("sizer", "PackComplete", 3, moveWatermark: true, Ct);
        await inbox.TryAddAsync("sizer", "c", "PackComplete", "{}", 6, Ct);
        await inbox.TryAddAsync("sizer", "b", "PackComplete", "{}", 5, Ct);
        await inbox.TryAddAsync("sizer", "otro", "BatchChange", "{}", 7, Ct);
        var cursor = (await inbox.GetRecoveryCursorAsync("sizer", "PackComplete", Ct))!;

        // El 4 entró antes de guardar el cursor: puede ser de otra numeración.
        Assert.Equal(new[] { 5L, 6L },
            await inbox.SequencesReceivedAfterAsync("sizer", "PackComplete", cursor.InboxWatermark, 3, 100, Ct));
        Assert.Equal(new[] { 6L },
            await inbox.SequencesReceivedAfterAsync("sizer", "PackComplete", cursor.InboxWatermark, 5, 100, Ct));

        // Sin moveWatermark la marca se queda donde estaba.
        await inbox.SaveRecoveryCursorAsync("sizer", "PackComplete", 6, moveWatermark: false, Ct);
        Assert.Equal(cursor.InboxWatermark,
            (await inbox.GetRecoveryCursorAsync("sizer", "PackComplete", Ct))!.InboxWatermark);
    }

    [Fact]
    public async Task Plc_event_resent_is_reported_as_duplicate()
    {
        await using var db = pg.CreateContext();
        var ingestor = new PlcEventIngestor(new EfInbox(db));
        const string body = """{"eventId":"77","type":"LotCodeRead","station":"recepcion","lotCode":"L-001"}""";

        var first = await ingestor.IngestAsync(body, Ct);
        var second = await ingestor.IngestAsync(body, Ct);

        Assert.True(first.Accepted);
        Assert.False(first.Duplicate);
        Assert.True(second.Accepted);
        Assert.True(second.Duplicate);
        Assert.Equal(1, await db.Inbox.CountAsync(Ct));
    }

    [Theory]
    [InlineData("""{"type":"LotCodeRead","station":"recepcion","lotCode":"L"}""")]
    [InlineData("""{"eventId":"1","type":"LotCodeRead","lotCode":"L"}""")]
    [InlineData("""{"eventId":"1","type":"Otro","station":"recepcion"}""")]
    [InlineData("""{"eventId":"1","type":"LotCodeRead","station":"recepcion"}""")]
    [InlineData("""{"eventId":"1","type":"InboundBinWeighed","station":"recepcion"}""")]
    [InlineData("""{"eventId":"1","type":"OutboundBinWeighed","station":"salida","weightKg":1}""")]
    [InlineData("""{"eventId":"1","type":"OutboundBinWeighed","station":"salida","binCode":"B"}""")]
    [InlineData("no es json")]
    public async Task Plc_event_missing_required_data_is_rejected(string body)
    {
        await using var db = pg.CreateContext();
        var ingestor = new PlcEventIngestor(new EfInbox(db));

        var result = await ingestor.IngestAsync(body, Ct);

        Assert.False(result.Accepted);
        Assert.NotNull(result.Error);
        Assert.Equal(0, await db.Inbox.CountAsync(Ct));
    }

    // Lo que la base no puede guardar se rechaza al entrar: en el inbox fallaría en cada intento y detendría la cola.
    [Theory]
    [InlineData("""{"eventId":"1","type":"LotCodeRead","station":"recepcion","lotCode":"L-1\u0000"}""", "lotCode no puede llevar caracteres de control.")]
    [InlineData("""{"eventId":"1","type":"LotCodeRead","station":"recepcion","lotCode":"L-1\n"}""", "lotCode no puede llevar caracteres de control.")]
    [InlineData("""{"eventId":"1","type":"OutboundBinWeighed","station":"salida","binCode":"B\u0000","outletId":1}""", "binCode no puede llevar caracteres de control.")]
    [InlineData("""{"eventId":"1\u0000","type":"LotCodeRead","station":"recepcion","lotCode":"L"}""", "eventId no puede llevar caracteres de control.")]
    [InlineData("""{"eventId":"1","type":"LotCodeRead","station":"recep\tcion","lotCode":"L"}""", "station no puede llevar caracteres de control.")]
    public async Task Plc_event_with_characters_the_database_cannot_store_is_rejected(string body, string reason)
    {
        await using var db = pg.CreateContext();

        var result = await new PlcEventIngestor(new EfInbox(db)).IngestAsync(body, Ct);

        Assert.False(result.Accepted);
        Assert.Equal(reason, result.Error);
        Assert.Equal(0, await db.Inbox.CountAsync(Ct));
    }

    // Lo que se acepta en el límite tiene que poder procesarse y guardarse: si un límite y su columna dejaran de
    // coincidir, el evento aceptado fallaría en cada intento. Por eso se procesa con el handler real y se guarda.
    [Theory]
    [InlineData("station", 50, "OutboundBinWeighed")]
    [InlineData("lotCode", 100, "LotCodeRead")]
    [InlineData("binCode", 100, "OutboundBinWeighed")]
    [InlineData("eventId", 149, "LotCodeRead")]
    public async Task Plc_event_with_a_value_longer_than_its_column_is_rejected_and_one_that_fits_is_stored(
        string field, int maxLength, string type)
    {
        // Con eventId, la estación también va al máximo: así la clave «station:eventId» llega a sus 200 caracteres.
        string Body(string value) => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["eventId"] = field == "eventId" ? value : "1",
            ["type"] = type,
            ["station"] = field == "station" ? value : field == "eventId" ? new string('s', 50) : "recepcion",
            ["lotCode"] = field == "lotCode" ? value : "L",
            ["binCode"] = field == "binCode" ? value : "B",
            ["outletId"] = 1,
        });
        await using var db = pg.CreateContext();
        var ingestor = new PlcEventIngestor(new EfInbox(db));

        var tooLong = await ingestor.IngestAsync(Body(new string('x', maxLength + 1)), Ct);
        var fits = await ingestor.IngestAsync(Body(new string('x', maxLength)), Ct);

        Assert.Equal($"{field} lleva a lo más {maxLength} caracteres.", tooLong.Error);
        Assert.True(fits.Accepted);
        await ProcessTheOnlyPlcMessage();
    }

    [Theory]
    [InlineData("InboundBinWeighed")]
    [InlineData("OutboundBinWeighed")]
    public async Task Plc_weight_that_does_not_fit_its_column_is_rejected_and_the_largest_that_fits_is_stored(string type)
    {
        string Body(string weight) =>
            $$"""{"eventId":"1","type":"{{type}}","station":"recepcion","binCode":"B","outletId":1,"weightKg":{{weight}}}""";
        await using var db = pg.CreateContext();
        var ingestor = new PlcEventIngestor(new EfInbox(db));

        var tooBig = await ingestor.IngestAsync(Body("1e10"), Ct);
        var negative = await ingestor.IngestAsync(Body("-1e10"), Ct);
        var fits = await ingestor.IngestAsync(Body("999999999.999"), Ct);

        Assert.StartsWith("weightKg no cabe", tooBig.Error);
        Assert.StartsWith("weightKg no cabe", negative.Error);
        Assert.True(fits.Accepted);
        await ProcessTheOnlyPlcMessage();
    }

    // Lo mismo que hace el InboxProcessor con un mensaje: el handler del PLC y un SaveChanges, que falla si algo no cabe.
    private async Task ProcessTheOnlyPlcMessage()
    {
        await using var db = pg.CreateContext();
        var message = await db.Inbox.SingleAsync(Ct);
        var handler = new PlcInboxHandler(new TraceabilityService(
            db, new EfOutbox(db), new FakeSizerGateway(), new RecordingNotifier(), new TraceabilityOptions()));
        await handler.HandleAsync(new InboxItem(
            message.Id, message.Source, message.MessageKey, message.EventType, message.Payload, message.ReceivedAt), Ct);
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Sizer_pack_resent_with_another_event_id_is_stored_once()
    {
        await using var db = pg.CreateContext();
        var ingestor = new SizerEventIngestor(new EfInbox(db));
        const string args = """{"PackId":"900","BatchGuid":"abc","OutletId":"1"}""";

        var first = await ingestor.IngestAsync($$"""{"Id":15,"EventName":"PackComplete","EventTime":"t1","EventArgs":{{args}}}""", Ct);
        var second = await ingestor.IngestAsync($$"""{"Id":16,"EventName":"PackComplete","EventTime":"t2","EventArgs":{{args}}}""", Ct);

        Assert.Equal(1, first);
        Assert.Equal(0, second);
    }

    [Fact]
    public async Task Unrecognized_sizer_body_is_kept_as_unparsed()
    {
        await using var db = pg.CreateContext();
        var ingestor = new SizerEventIngestor(new EfInbox(db));

        var added = await ingestor.IngestAsync("""{"algo":1,"raro":2}""", Ct);

        Assert.Equal(1, added);
        var message = await db.Inbox.SingleAsync(Ct);
        Assert.Equal(SizerEventIngestor.UnparsedType, message.EventType);
    }
}
