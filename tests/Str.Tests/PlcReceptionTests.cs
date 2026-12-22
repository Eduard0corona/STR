using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Infrastructure;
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
    private readonly PlcRejections _rejections = new(pg.RejectedRequestLog(), TimeProvider.System);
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
    public async Task The_read_wakes_the_inbox_processor_instead_of_waiting_for_its_next_round()
    {
        // Sin el aviso, el procesador ocioso duerme hasta 1 s: con una espera de 700 ms, la segunda lectura, que llega
        // cuando ya se durmió, contestaría 202. Es lo que deja margen dentro de los 5 s que da el PLC.
        await RegisterLot("L-1");
        var client = await Start(waitMs: 700);
        Assert.Equal(HttpStatusCode.OK, (await Post(client, Reads, Read("R-1", "L-1"))).StatusCode);
        await Task.Delay(100, Ct);

        var second = await Post(client, Reads, Read("R-2", "L-1", "2026-12-11T08:16:30-07:00"));

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("valid", await Text(second, "decision"));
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
        Assert.Equal(1, await Query(db => db.Inbox.CountAsync(m => m.EventType == PlcV1EventTypes.ReceptionRead, Ct)));
        // El reenvío desde el CSV deja además su registro, uno solo; sobre un bin válido no cambia nada.
        Assert.Equal(1, await Query(db => db.Inbox.CountAsync(m => m.EventType == PlcV1EventTypes.ReceptionReadFromCsv, Ct)));
        await WaitUntil(async () => await Query(db => db.Inbox.CountAsync(m => m.ProcessedAt == null, Ct)) == 0);
        Assert.Equal(InboundBinStatus.Validated, (await Query(db => db.InboundBins.SingleAsync(Ct))).Status);
        Assert.Empty((await _rejections.RecentAsync(50, Ct)));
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
        var rejections = (await _rejections.RecentAsync(50, Ct));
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

        // Reenviada desde el CSV: repite failed y no un pending que dejaría el bin esperando.
        var resent = await Post(client, Reads, Read("R-1", "L-1", resent: true));
        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        Assert.Equal("failed", await Text(resent, "decision"));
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
        Assert.Equal(PlcReception.ReadStatusEndpoint, Assert.Single((await _rejections.RecentAsync(50, Ct))).Endpoint);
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
    public async Task A_weight_id_reused_with_another_reading_or_weight_is_refused()
    {
        // Si el PLC reiniciara su numeración (M3), un peso nuevo llegaría con el id de uno anterior: tomarlo por
        // reenvío lo daría por entregado sin guardarlo.
        await RegisterLot("L-1");
        var client = await Start();
        await Post(client, Reads, Read("R-2", "L-1"));
        Assert.Equal(HttpStatusCode.OK, (await Post(client, Weights, Weight("W-2", "R-2", 380.5m))).StatusCode);

        var otherReading = await Post(client, Weights, Weight("W-2", "R-7", 380.5m));
        var otherWeight = await Post(client, Weights, Weight("W-2", "R-2", 400m));

        Assert.Equal(HttpStatusCode.Conflict, otherReading.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, otherWeight.StatusCode);
        Assert.Equal(2, (await _rejections.RecentAsync(50, Ct)).Count(r => r.Endpoint == PlcReception.WeightsEndpoint && r.StatusCode == 409));
        await WaitUntil(async () => await Query(db => db.Inbox.AllAsync(m => m.ProcessedAt != null, Ct)));
        Assert.Equal(380.5m, (await Query(db => db.InboundBins.SingleAsync(Ct))).NetWeightKg);
        Assert.Empty(await Query(db => db.UnlinkedWeights.ToListAsync(Ct)));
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
    [InlineData(Reads, """{"requestId":"R-1","station":"recepcion-1","lotCode":"L-1","occurredAt":"2026-12-11T08:15:30"}""", "con zona")]
    [InlineData(Reads, """{"requestId":"R-1","station":"recepcion-1","lotCode":"L-1","occurredAt":1765466130}""", "con zona")]
    [InlineData(Weights, """{"requestId":"W-1","station":"recepcion-1","readRequestId":"R-1","netWeightKg":380,"occurredAt":"2026-12-11T08:15:41"}""", "con zona")]
    [InlineData(Reads, """{"requestId":"R-1","station":"recepcion-1","lotCode":"L-1\u0000","occurredAt":"2026-12-11T08:15:30-07:00"}""", "caracteres de control")]
    [InlineData(Reads, """{"requestId":"R-1","station":"recepcion-1","lotCode":"L-1\n","occurredAt":"2026-12-11T08:15:30-07:00"}""", "caracteres de control")]
    [InlineData(Weights, """{"requestId":"W-1","station":"recepcion-1","netWeightKg":380,"occurredAt":"2026-12-11T08:15:41-07:00"}""", "Falta readRequestId.")]
    [InlineData(Weights, """{"requestId":"W-1","station":"recepcion-1","readRequestId":"R-1","netWeightKg":0,"occurredAt":"2026-12-11T08:15:41-07:00"}""", "mayor que 0")]
    [InlineData(Weights, """{"requestId":"W-1","station":"recepcion-1","readRequestId":"R-1","occurredAt":"2026-12-11T08:15:41-07:00"}""", "Falta netWeightKg.")]
    public async Task A_malformed_request_is_refused_recorded_and_not_stored(string path, string body, string reason)
    {
        var client = await Start(processInbox: false);

        var response = await Post(client, path, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, await Text(response, "error"));
        var rejection = Assert.Single((await _rejections.RecentAsync(50, Ct)));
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
        var rejection = Assert.Single((await _rejections.RecentAsync(50, Ct)));
        Assert.Equal(("POST /integrations/plc/events", "recepcion-1", "7"), (rejection.Endpoint, rejection.Station, rejection.RequestId));
        Assert.Contains("type debe ser uno de", rejection.Reason);
    }
}

/// <summary>
/// Con la base caída, el contrato promete 503 y no un 500 sin cuerpo: con 503 el PLC guarda el request en su CSV y lo
/// reenvía. La base de este host apunta a un puerto donde nadie escucha.
/// </summary>
public sealed class PlcReceptionWithoutDatabaseTests : IAsyncLifetime
{
    private IntegrationEndpointsHost _host = null!;

    public async Task InitializeAsync() =>
        _host = await IntegrationEndpointsHost.StartAsync(
            "Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2", TimeProvider.System);

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData("/integrations/plc/v1/reception/reads", """{"requestId":"R-1","station":"recepcion-1","lotCode":"L-1","occurredAt":"2026-12-11T08:15:30-07:00"}""")]
    [InlineData("/integrations/plc/v1/reception/weights", """{"requestId":"W-1","station":"recepcion-1","readRequestId":"R-1","netWeightKg":380,"occurredAt":"2026-12-11T08:15:41-07:00"}""")]
    public async Task A_valid_request_that_cannot_be_stored_is_answered_503_to_be_resent(string path, string body)
    {
        var response = await _host.Client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("mismo requestId", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_status_query_is_answered_503_too()
    {
        var response = await _host.Client.GetAsync("/integrations/plc/v1/reception/reads/recepcion-1/R-1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}

/// <summary>El aviso al procesador tiene que llegar al mismo objeto que el procesador espera.</summary>
public sealed class InboxSignalRegistrationTests
{
    [Fact]
    public async Task The_signal_the_endpoints_use_is_the_one_the_inbox_processor_waits_on()
    {
        await using var services = new ServiceCollection()
            .AddInfrastructure("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str")
            .BuildServiceProvider();

        var signal = services.GetRequiredService<InboxSignal>();
        Assert.Same(signal, services.GetRequiredService<IInboxSignal>());

        // Un aviso despierta al que espera; varios seguidos cuentan como uno.
        signal.Notify();
        signal.Notify();
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.False(await signal.WaitAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None));
    }
}

/// <summary>
/// Los rechazos del PLC: se limpian antes de guardarse, y el PLC recibe su respuesta aunque la base falle o tarde.
/// </summary>
public sealed class PlcRejectionsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task What_came_in_a_malformed_request_is_cleaned_before_it_is_stored()
    {
        var store = new InMemoryRejectedRequestLog();
        var rejection = await new PlcRejections(store, TimeProvider.System)
            .RecordAsync("POST /x", 400, "plc\n- PLC: bien.", new string('x', 100), "línea 1\r\nlínea 2");

        Assert.Equal("plc?- PLC: bien.", rejection.Station);
        Assert.Equal(new string('x', PlcRejections.MaxIdLength) + "…", rejection.RequestId);
        Assert.Equal("línea 1??línea 2", rejection.Reason);
        var stored = Assert.Single(await store.RecentAsync(PlcEventIngestor.Source, 10, CancellationToken.None));
        Assert.Equal((rejection.Station, rejection.RequestId, rejection.Reason), (stored.Station, stored.RequestId, stored.Reason));
    }

    [Fact]
    public void Clean_never_leaves_half_a_character()
    {
        // Un surrogate suelto o el carácter nulo harían fallar el guardado en PostgreSQL.
        Assert.Equal("a?b", PlcRejections.Clean("a" + '\ud800' + "b", 10));
        Assert.Equal("a?b", PlcRejections.Clean("a" + '\udc00' + "b", 10));
        Assert.Equal("a?", PlcRejections.Clean("a" + '\ud800', 10));
        Assert.Equal("a?b", PlcRejections.Clean("a\0b", 10));
        // Un emoji ocupa dos caracteres: entra completo o se corta antes, nunca a la mitad.
        Assert.Equal("ab😀", PlcRejections.Clean("ab😀", 4));
        Assert.Equal("ab…", PlcRejections.Clean("ab😀", 3));
        Assert.Equal("abc", PlcRejections.Clean("abc", 3));
        Assert.Equal("abc…", PlcRejections.Clean("abcd", 3));
    }

    [Fact]
    public async Task The_plc_gets_its_answer_even_if_the_database_fails()
    {
        var rejection = await new PlcRejections(new FailingStore(), TimeProvider.System)
            .RecordAsync("POST /x", 400, "plc", "R-1", "motivo");

        Assert.Equal("R-1", rejection.RequestId);
    }

    [Fact]
    public async Task A_slow_database_does_not_hold_the_answer_past_the_timeout()
    {
        var time = new FakeTimeProvider(T0);
        var store = new HangingStore();
        var recording = new PlcRejections(store, time).RecordAsync("POST /x", 400, "plc", "R-1", "motivo");
        await store.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(recording.IsCompleted);

        time.Advance(PlcRejections.StoreTimeout);

        Assert.Equal("R-1", (await recording.WaitAsync(TimeSpan.FromSeconds(5))).RequestId);
    }

    private sealed class FailingStore : IRejectedRequestLog
    {
        public Task RecordAsync(RejectedRequest request, CancellationToken ct) =>
            throw new InvalidOperationException("La base no responde.");

        public Task<IReadOnlyList<RejectedRequest>> RecentAsync(string source, int limit, CancellationToken ct) =>
            throw new InvalidOperationException("La base no responde.");
    }

    private sealed class HangingStore : IRejectedRequestLog
    {
        public TaskCompletionSource Called { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task RecordAsync(RejectedRequest request, CancellationToken ct)
        {
            Called.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }

        public Task<IReadOnlyList<RejectedRequest>> RecentAsync(string source, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<RejectedRequest>>([]);
    }
}

/// <summary>Los rechazos en la base: siguen ahí después de reiniciar STR, y solo quedan los más recientes de cada origen.</summary>
[Collection(PostgresCollection.Name)]
public sealed class EfRejectedRequestLogTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken Ct = CancellationToken.None;

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Rejections_are_still_there_after_a_restart_newest_first()
    {
        var time = new FakeTimeProvider(T0);
        var before = new PlcRejections(pg.RejectedRequestLog(), time);
        await before.RecordAsync(PlcReception.ReadsEndpoint, 400, "recepcion-1", "R-1", "Falta occurredAt.");
        time.Advance(TimeSpan.FromSeconds(1));
        await before.RecordAsync(PlcReception.WeightsEndpoint, 409, "recepcion-1", "W-1", "El requestId ya se usó.");

        // Otra instancia, como al volver a arrancar STR: lee lo que quedó en la base.
        var after = new PlcRejections(pg.RejectedRequestLog(), time);
        var recent = await after.RecentAsync(10, Ct);

        Assert.Equal(
            [
                new PlcRejection(T0.AddSeconds(1), PlcReception.WeightsEndpoint, 409, "recepcion-1", "W-1", "El requestId ya se usó."),
                new PlcRejection(T0, PlcReception.ReadsEndpoint, 400, "recepcion-1", "R-1", "Falta occurredAt."),
            ],
            recent);
        Assert.Equal("W-1", Assert.Single(await after.RecentAsync(1, Ct)).RequestId);
    }

    [Fact]
    public async Task Only_the_newest_of_each_source_are_kept()
    {
        var log = pg.RejectedRequestLog(keep: 3);
        for (var i = 1; i <= 5; i++)
            await log.RecordAsync(new RejectedRequest("plc", T0.AddSeconds(i), "POST /x", 400, "plc", $"R-{i}", "motivo"), Ct);
        await log.RecordAsync(new RejectedRequest("otro", T0, "POST /y", 400, null, "X-1", "motivo"), Ct);

        Assert.Equal(["R-5", "R-4", "R-3"], (await log.RecentAsync("plc", 10, Ct)).Select(r => r.RequestId));
        Assert.Equal(["X-1"], (await log.RecentAsync("otro", 10, Ct)).Select(r => r.RequestId));
        await using var db = pg.CreateContext();
        Assert.Equal(4, await db.RejectedRequests.CountAsync(Ct));
    }

    [Fact]
    public async Task What_postgres_would_refuse_is_cleaned_and_stored()
    {
        var rejections = new PlcRejections(pg.RejectedRequestLog(), TimeProvider.System);

        await rejections.RecordAsync(
            "POST /x", 400, "plc" + '\ud800' + "\0", new string('x', 100), new string('y', PlcRejections.MaxReasonLength + 50));

        // Si no se hubiera podido guardar, RecordAsync lo deja solo en el log y aquí no habría nada.
        var stored = Assert.Single(await rejections.RecentAsync(10, Ct));
        Assert.Equal("plc??", stored.Station);
        Assert.Equal(PlcRejections.MaxIdLength + 1, stored.RequestId!.Length);
        Assert.Equal(PlcRejections.MaxReasonLength + 1, stored.Reason.Length);
    }
}
