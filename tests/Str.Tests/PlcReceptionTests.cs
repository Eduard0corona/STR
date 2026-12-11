using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Str.Application.Traceability;
using Str.Domain.Traceability;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;
using Str.Integrations.Plc;

namespace Str.Tests;

/// <summary>
/// La recepción del contrato v1 por HTTP, con el inbox, el InboxProcessor y los handlers reales, como en la API. Lo
/// que importa: el PLC recibe la decisión en el mismo request, un request repetido no duplica nada, un id reusado con
/// otro contenido no suelta un bin con la decisión de otro, y el peso queda en su propio bin.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PlcReceptionEndpointTests(PostgresFixture pg) : IAsyncLifetime
{
    private const string Station = "recepcion-1";
    private const string Reads = "/integrations/plc/v1/reception/reads";
    private const string Weights = "/integrations/plc/v1/reception/weights";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly NotificationProbe _probe = new();
    private readonly PlcRejections _rejections = new(TimeProvider.System);
    private IntegrationEndpointsHost? _host;

    public Task InitializeAsync() => pg.ResetAsync();

    public async Task DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
    }

    private async Task<HttpClient> Start(bool processInbox = true, int waitMs = 4000)
    {
        _host = await IntegrationEndpointsHost.StartWithInboxAsync(
            pg, _probe, _rejections, new PlcOptions { DecisionWaitMilliseconds = waitMs }, processInbox);
        return _host.Client;
    }

    private async Task RegisterLot(string code)
    {
        await using var db = pg.CreateContext();
        db.Lots.Add(new Lot(code, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(Ct);
    }

    private static string Read(string requestId, string lotCode, string occurredAt = "2026-12-11T08:15:30-07:00",
        bool? resent = null) =>
        JsonSerializer.Serialize(new { requestId, station = Station, lotCode, occurredAt, resent });

    private static string Weight(string requestId, string readRequestId, decimal netWeightKg) =>
        JsonSerializer.Serialize(new
        {
            requestId, station = Station, readRequestId, netWeightKg, occurredAt = "2026-12-11T08:15:41-07:00",
        });

    private static Task<HttpResponseMessage> Post(HttpClient client, string path, string body) =>
        client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private static async Task<string?> Text(HttpResponseMessage response, string property) =>
        (await Json(response)).GetProperty(property).GetString();

    private static Task<HttpResponseMessage> Status(HttpClient client, string requestId, string station = Station) =>
        client.GetAsync($"{Reads}/{Uri.EscapeDataString(station)}/{Uri.EscapeDataString(requestId)}", Ct);

    private async Task<T> Query<T>(Func<StrDbContext, Task<T>> query)
    {
        await using var db = pg.CreateContext();
        return await query(db);
    }

    private static async Task WaitUntil(Func<Task<bool>> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("No se cumplió a tiempo.");
            await Task.Delay(50, Ct);
        }
    }

    // ---------- Lectura y su decisión ----------

    [Fact]
    public async Task A_registered_lot_is_answered_valid_in_the_same_request()
    {
        await RegisterLot("L-2026-1201");
        var client = await Start();

        var response = await Post(client, Reads, Read("R-000123", "L-2026-1201"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("R-000123", body.GetProperty("requestId").GetString());
        Assert.Equal("valid", body.GetProperty("decision").GetString());
        Assert.Equal("L-2026-1201", body.GetProperty("lotCode").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("reason").ValueKind);

        var bin = await Query(db => db.InboundBins.SingleAsync(Ct));
        Assert.Equal((Station, "R-000123", InboundBinStatus.Validated), (bin.Station, bin.RequestId, bin.Status));
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 15, 15, 30, TimeSpan.Zero), bin.ReadAt);
        Assert.Equal("valid", await Text(await Status(client, "R-000123"), "status"));
    }

    [Fact]
    public async Task An_unknown_lot_is_answered_review_and_the_status_follows_the_operator()
    {
        var client = await Start();

        var response = await Post(client, Reads, Read("R-000124", "L-9999"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("review", body.GetProperty("decision").GetString());
        Assert.Equal("Lote no registrado", body.GetProperty("reason").GetString());
        Assert.Equal("review", await Text(await Status(client, "R-000124"), "status"));

        var binId = await Query(db => db.InboundBins.Select(b => b.Id).SingleAsync(Ct));
        using (var scope = _host!.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<TraceabilityService>()
                .ReleaseInboundBinAsync(binId, "ana", DateTimeOffset.UtcNow, Ct);
            await scope.ServiceProvider.GetRequiredService<StrDbContext>().SaveChangesAsync(Ct);
        }

        var status = await Json(await Status(client, "R-000124"));
        Assert.Equal("released", status.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, status.GetProperty("decidedAt").ValueKind);
        // Repetir la lectura contesta lo mismo que la primera vez: empezó en revisión.
        Assert.Equal("review", await Text(await Post(client, Reads, Read("R-000124", "L-9999")), "decision"));
    }

    [Fact]
    public async Task A_repeated_read_gets_the_same_answer_and_creates_nothing_new()
    {
        await RegisterLot("L-1");
        var client = await Start();

        var first = await Post(client, Reads, Read("R-1", "L-1"));
        // Reenviado desde el CSV: resent no cuenta, y otra forma de escribir la misma hora tampoco.
        var resent = await Post(client, Reads, Read("R-1", "L-1", "2026-12-11T15:15:30Z", resent: true));

        Assert.Equal("valid", await Text(first, "decision"));
        Assert.Equal("valid", await Text(resent, "decision"));
        Assert.Equal(1, await Query(db => db.InboundBins.CountAsync(Ct)));
        Assert.Equal(1, await Query(db => db.Inbox.CountAsync(Ct)));
        Assert.Empty(_rejections.Snapshot());
    }

    [Fact]
    public async Task A_reused_id_with_other_content_is_refused_and_does_not_get_the_other_bins_decision()
    {
        // Si el PLC reiniciara su numeración (M3), un bin nuevo llegaría con un id ya usado.
        await RegisterLot("L-1");
        var client = await Start();
        Assert.Equal("valid", await Text(await Post(client, Reads, Read("R-1", "L-1")), "decision"));

        var otherBin = await Post(client, Reads, Read("R-1", "L-1", "2026-12-11T09:00:00-07:00"));
        var aWeight = await Post(client, Weights, Weight("R-1", "R-0", 380m));

        Assert.Equal(HttpStatusCode.Conflict, otherBin.StatusCode);
        Assert.Contains("ya se usó con otro contenido", await Text(otherBin, "error"));
        Assert.Equal(HttpStatusCode.Conflict, aWeight.StatusCode);
        Assert.Equal(1, await Query(db => db.InboundBins.CountAsync(Ct)));
        var rejections = _rejections.Snapshot();
        Assert.Equal([PlcReception.WeightsEndpoint, PlcReception.ReadsEndpoint], rejections.Select(r => r.Endpoint));
        Assert.All(rejections, r => Assert.Equal((409, Station, "R-1"), (r.StatusCode, r.Station, r.RequestId)));
    }

    [Fact]
    public async Task Without_the_inbox_processor_the_read_is_answered_202_and_its_status_is_pending_then_failed()
    {
        var client = await Start(processInbox: false, waitMs: 300);

        var response = await Post(client, Reads, Read("R-1", "L-1"));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("pending", await Text(response, "status"));
        Assert.Equal("pending", await Text(await Status(client, "R-1"), "status"));

        // Agotó sus intentos: STR ya no la va a procesar y el PLC no debe esperarla para siempre.
        await using (var db = pg.CreateContext())
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE inbox_messages SET attempts = {InboxProcessor.MaxAttempts}", Ct);
        Assert.Equal("failed", await Text(await Status(client, "R-1"), "status"));
    }

    [Fact]
    public async Task The_status_of_an_unknown_reading_is_404_and_a_malformed_id_is_400()
    {
        var client = await Start(processInbox: false);

        var unknown = await Status(client, "R-404");
        var malformed = await Status(client, "R 1");

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        // Solo el mal formado es un rechazo: preguntar por una lectura que no existe es válido.
        Assert.Equal(PlcReception.ReadStatusEndpoint, Assert.Single(_rejections.Snapshot()).Endpoint);
    }

    // ---------- Peso ----------

    [Fact]
    public async Task A_weight_is_accepted_at_once_and_goes_to_its_own_reading()
    {
        await RegisterLot("L-1");
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-1"));
        await Post(client, Reads, Read("R-2", "L-1", "2026-12-11T08:16:00-07:00"));

        var response = await Post(client, Weights, Weight("W-2", "R-2", 380.5m));
        var repeated = await Post(client, Weights, Weight("W-2", "R-2", 380.5m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await Json(response)).GetProperty("duplicate").GetBoolean());
        Assert.True((await Json(repeated)).GetProperty("duplicate").GetBoolean());
        await WaitUntil(async () => await Query(db => db.Inbox.AllAsync(m => m.ProcessedAt != null, Ct)));
        var bins = await Query(db => db.InboundBins.OrderBy(b => b.Id).ToListAsync(Ct));
        // El peso de R-2 no cae en R-1, aunque R-1 sea la lectura más antigua sin peso.
        Assert.Null(bins[0].NetWeightKg);
        Assert.Equal(380.5m, bins[1].NetWeightKg);
    }

    [Fact]
    public async Task A_weight_that_arrives_before_its_reading_is_linked_when_the_reading_comes()
    {
        await RegisterLot("L-1");
        var client = await Start();

        await Post(client, Weights, Weight("W-1", "R-1", 401.2m));
        await WaitUntil(async () => await Query(db => db.UnlinkedWeights.AnyAsync(Ct)));
        Assert.Equal(UnlinkedWeight.ReadingNotYetReceived, (await Query(db => db.UnlinkedWeights.SingleAsync(Ct))).Reason);

        Assert.Equal("valid", await Text(await Post(client, Reads, Read("R-1", "L-1")), "decision"));

        Assert.Equal(401.2m, (await Query(db => db.InboundBins.SingleAsync(Ct))).NetWeightKg);
        Assert.NotNull((await Query(db => db.UnlinkedWeights.SingleAsync(Ct))).LinkedAt);
    }

    // ---------- Requests mal formados ----------

    [Theory]
    [InlineData(Reads, "no es json", "JSON inválido")]
    [InlineData(Reads, """{"station":"recepcion-1","lotCode":"L-1","occurredAt":"2026-12-11T08:15:30-07:00"}""", "Falta requestId.")]
    [InlineData(Reads, """{"requestId":"R-1","station":"recepción 1","lotCode":"L-1","occurredAt":"2026-12-11T08:15:30-07:00"}""", "station lleva de 1 a 64")]
    [InlineData(Reads, """{"requestId":"R-1","station":"recepcion-1","occurredAt":"2026-12-11T08:15:30-07:00"}""", "Falta lotCode.")]
    [InlineData(Reads, """{"requestId":"R-1","station":"recepcion-1","lotCode":"L-1"}""", "Falta occurredAt.")]
    [InlineData(Weights, """{"requestId":"W-1","station":"recepcion-1","netWeightKg":380,"occurredAt":"2026-12-11T08:15:41-07:00"}""", "Falta readRequestId.")]
    [InlineData(Weights, """{"requestId":"W-1","station":"recepcion-1","readRequestId":"R-1","netWeightKg":0,"occurredAt":"2026-12-11T08:15:41-07:00"}""", "mayor que 0")]
    [InlineData(Weights, """{"requestId":"W-1","station":"recepcion-1","readRequestId":"R-1","occurredAt":"2026-12-11T08:15:41-07:00"}""", "Falta netWeightKg.")]
    public async Task A_malformed_request_is_refused_recorded_and_not_stored(string path, string body, string reason)
    {
        var client = await Start(processInbox: false);

        var response = await Post(client, path, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, await Text(response, "error"));
        var rejection = Assert.Single(_rejections.Snapshot());
        Assert.Equal((400, $"POST {path}"), (rejection.StatusCode, rejection.Endpoint));
        Assert.Contains(reason, rejection.Reason);
        Assert.Equal(0, await Query(db => db.Inbox.CountAsync(Ct)));
    }

    [Fact]
    public async Task A_lot_code_longer_than_the_column_is_refused()
    {
        var client = await Start(processInbox: false);

        var response = await Post(client, Reads, Read("R-1", new string('L', 101)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("a lo más 100", await Text(response, "error"));
    }

    [Fact]
    public async Task A_malformed_event_of_the_provisional_contract_is_also_recorded()
    {
        var client = await Start(processInbox: false);

        var response = await Post(client, "/integrations/plc/events", """{"eventId":"7","station":"recepcion-1","type":"Otro"}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var rejection = Assert.Single(_rejections.Snapshot());
        Assert.Equal(("POST /integrations/plc/events", "recepcion-1", "7"), (rejection.Endpoint, rejection.Station, rejection.RequestId));
        Assert.Contains("type debe ser uno de", rejection.Reason);
    }
}

/// <summary>Los rechazos que se muestran: los más recientes primero, con tope, y sin caracteres de control.</summary>
public sealed class PlcRejectionsTests
{
    [Fact]
    public void Keeps_the_newest_up_to_its_capacity()
    {
        var rejections = new PlcRejections(TimeProvider.System);
        for (var i = 0; i < PlcRejections.Capacity + 5; i++)
            rejections.Record("POST /x", 400, "plc", $"R-{i}", "motivo");

        var snapshot = rejections.Snapshot();
        Assert.Equal(PlcRejections.Capacity, snapshot.Count);
        Assert.Equal($"R-{PlcRejections.Capacity + 4}", snapshot[0].RequestId);
        Assert.Equal("R-5", snapshot[^1].RequestId);
        Assert.Equal(3, rejections.Snapshot(3).Count);
    }

    [Fact]
    public void What_came_in_a_malformed_request_is_cleaned_before_it_is_shown()
    {
        var rejection = new PlcRejections(TimeProvider.System)
            .Record("POST /x", 400, "plc\n- PLC: bien.", new string('x', 100), "línea 1\r\nlínea 2");

        Assert.Equal("plc?- PLC: bien.", rejection.Station);
        Assert.Equal(new string('x', PlcRejections.MaxIdLength) + "…", rejection.RequestId);
        Assert.Equal("línea 1??línea 2", rejection.Reason);
    }
}
