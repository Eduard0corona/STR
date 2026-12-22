using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Str.Application.Traceability;
using Str.Domain.Traceability;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Queries;
using Str.Integrations.Plc;

namespace Str.Tests;

/// <summary>
/// Lo que salió de la junta del 19 de diciembre con el mecatrónico (ADR 0023): el operador decide un bin en revisión
/// con el botón del panel y el PLC se lo avisa a STR; el bin de salida trae su salida; una lectura fallida llega como
/// «No read»; y el requestId es un entero que puede venir como número.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PlcDecisionTests(PostgresFixture pg) : IAsyncLifetime
{
    private const string Station = "recepcion-1";
    private const string Reads = "/integrations/plc/v1/reception/reads";
    private const string Weights = "/integrations/plc/v1/reception/weights";
    private const string Decisions = "/integrations/plc/v1/reception/decisions";
    private const string OutboundBins = "/integrations/plc/v1/outbound-bins";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly NotificationProbe _probe = new();
    private readonly PlcRejections _rejections = new(pg.RejectedRequestLog(), TimeProvider.System);
    private IntegrationEndpointsHost? _host;

    public Task InitializeAsync() => pg.ResetAsync();

    public async Task DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
    }

    private async Task<HttpClient> Start(bool processInbox = true)
    {
        _host = await IntegrationEndpointsHost.StartWithInboxAsync(
            pg, _probe, _rejections, new PlcOptions { DecisionWaitMilliseconds = 4000 }, processInbox);
        return _host.Client;
    }

    private async Task RegisterLot(string code, bool closed = false)
    {
        await using var db = pg.CreateContext();
        var lot = new Lot(code, DateTimeOffset.UtcNow);
        if (closed)
        {
            lot.Activate(null, DateTimeOffset.UtcNow);
            lot.Close(DateTimeOffset.UtcNow);
        }
        db.Lots.Add(lot);
        await db.SaveChangesAsync(Ct);
    }

    private static string Read(object requestId, string lotCode) =>
        JsonSerializer.Serialize(new { requestId, station = Station, lotCode, occurredAt = "2026-12-19T08:15:30-07:00" });

    // Una lectura que el PLC reenvía desde su CSV: STR estaba caído y el operador dejó pasar el bin.
    private static string ResentRead(object requestId, string lotCode) =>
        JsonSerializer.Serialize(new
        {
            requestId, station = Station, lotCode, occurredAt = "2026-12-19T08:15:30-07:00", resent = true,
        });

    private static string Decision(string requestId, string readRequestId, string decision, string? @operator = null) =>
        JsonSerializer.Serialize(new
        {
            requestId, station = Station, readRequestId, decision, @operator, occurredAt = "2026-12-19T08:16:02-07:00",
        });

    private static Task<HttpResponseMessage> Post(HttpClient client, string path, string body) =>
        client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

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

    private Task<InboundBin> Bin(string requestId = "R-1") =>
        Query(db => db.InboundBins.SingleAsync(b => b.RequestId == requestId, Ct));
    private Task<ReceptionDecision> OnlyDecision() => Query(db => db.ReceptionDecisions.SingleAsync(Ct));

    // El aviso de una decisión que no se aplicó sale en FlushAsync, después del commit: sin él, nadie se entera de que
    // el panel decidió algo que STR no registró.
    private Task WaitForWarning() => WaitUntil(() => Task.FromResult(_probe.Flushed.Contains("warning")));

    private Task WaitForDecisionOutcome(ReceptionDecisionOutcome? notThis = null) =>
        WaitUntil(async () => await Query(db => db.ReceptionDecisions.AnyAsync(
            d => notThis == null || d.Outcome != notThis, Ct)));

    // ---------- La decisión del botón ----------

    [Fact]
    public async Task The_panel_releases_a_bin_in_review_and_the_status_follows()
    {
        // Otro lote activo, para que una ligadura equivocada tenga a dónde ir. El bin queda en revisión porque su lote,
        // registrado, ya cerró: es el caso en que liberar con el botón sí lo liga a su lote.
        await RegisterLot("L-OTRO");
        await RegisterLot("L-CERRADO", closed: true);
        var client = await Start();
        await Post(client, Reads, Read("R-0", "L-OTRO"));
        Assert.Equal("review", (await Json(await Post(client, Reads, Read("R-1", "L-CERRADO")))).GetProperty("decision").GetString());

        var response = await Post(client, Decisions, Decision("D-1", "R-1", "released"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await Json(response)).GetProperty("duplicate").GetBoolean());
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Released);
        var bin = await Bin();
        Assert.Equal(ReceptionDecision.Panel, bin.ReviewedBy);
        Assert.Equal("L-CERRADO", (await Query(db => db.Lots.SingleAsync(l => l.Id == bin.LotId, Ct))).Code);
        var decision = await OnlyDecision();
        Assert.Equal((ReceptionDecisionOutcome.Applied, bin.Id), (decision.Outcome, decision.InboundBinId));
        var status = await Json(await client.GetAsync($"{Reads}/{Station}/R-1", Ct));
        Assert.Equal("released", status.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_rejection_keeps_who_decided_when_the_panel_says_it()
    {
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-NUEVO"));

        await Post(client, Decisions, Decision("D-1", "R-1", "rejected", @operator: "op-17"));

        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);
        Assert.Equal("op-17", (await Bin()).ReviewedBy);
    }

    [Fact]
    public async Task A_decision_that_arrives_before_its_reading_waits_and_is_applied_when_the_reading_comes()
    {
        var client = await Start();

        await Post(client, Decisions, Decision("D-1", "R-1", "rejected"));
        await WaitForDecisionOutcome();
        Assert.Equal(ReceptionDecisionOutcome.WaitingForRead, (await OnlyDecision()).Outcome);

        await Post(client, Reads, Read("R-1", "L-NUEVO"));

        await WaitUntil(async () => (await OnlyDecision()).Outcome == ReceptionDecisionOutcome.Applied);
        Assert.Equal(InboundBinStatus.Rejected, (await Bin()).Status);
    }

    [Fact]
    public async Task Of_two_decisions_waiting_for_the_same_reading_the_first_wins()
    {
        var client = await Start();

        // El CSV fuera de orden: dos decisiones contrarias antes que su lectura.
        await Post(client, Decisions, Decision("D-1", "R-1", "rejected"));
        await Post(client, Decisions, Decision("D-2", "R-1", "released"));
        await WaitUntil(async () => await Query(db => db.ReceptionDecisions.CountAsync(Ct)) == 2);
        await Post(client, Reads, Read("R-1", "L-NUEVO"));

        await WaitUntil(async () => await Query(db => db.ReceptionDecisions.AllAsync(
            d => d.Outcome != ReceptionDecisionOutcome.WaitingForRead, Ct)));
        var outcomes = await Query(db => db.ReceptionDecisions.OrderBy(d => d.Id)
            .Select(d => d.Outcome).ToListAsync(Ct));
        Assert.Equal([ReceptionDecisionOutcome.Applied, ReceptionDecisionOutcome.Ignored], outcomes);
        Assert.Equal(InboundBinStatus.Rejected, (await Bin()).Status);
    }

    [Fact]
    public async Task Waiting_decisions_end_the_same_as_if_they_came_after_their_reading()
    {
        var client = await Start();

        // Liberar un «No read» lo deja rechazado (se saca a mano); el rechazo que sigue ya no cambia nada, como por el
        // camino directo.
        await Post(client, Decisions, Decision("D-1", "R-1", "released"));
        await Post(client, Decisions, Decision("D-2", "R-1", "rejected"));
        await WaitUntil(async () => await Query(db => db.ReceptionDecisions.CountAsync(Ct)) == 2);
        await Post(client, Reads, Read("R-1", "No read"));

        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);
        var outcomes = await Query(db => db.ReceptionDecisions.OrderBy(d => d.Id)
            .Select(d => d.Outcome).ToListAsync(Ct));
        Assert.Equal([ReceptionDecisionOutcome.Applied, ReceptionDecisionOutcome.Ignored], outcomes);
    }

    [Fact]
    public async Task A_waiting_release_whose_reading_turns_out_valid_changes_nothing()
    {
        await RegisterLot("L-1");
        var client = await Start();
        await Post(client, Decisions, Decision("D-1", "R-1", "released"));
        await WaitForDecisionOutcome();

        await Post(client, Reads, Read("R-1", "L-1"));

        await WaitUntil(async () => (await OnlyDecision()).Outcome == ReceptionDecisionOutcome.Ignored);
        Assert.Equal(InboundBinStatus.Validated, (await Bin()).Status);
    }

    [Fact]
    public async Task A_rejection_of_a_valid_bin_is_recorded_because_the_bin_did_not_enter()
    {
        // La respuesta de STR a la lectura se perdió y el operador no presionó continuar (ADR 0023).
        await RegisterLot("L-1");
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-1"));

        await Post(client, Decisions, Decision("D-1", "R-1", "rejected"));

        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);
        Assert.Null((await Bin()).LotId);
        Assert.Equal(ReceptionDecisionOutcome.Applied, (await OnlyDecision()).Outcome);
        await WaitForWarning();
    }

    [Fact]
    public async Task A_rejection_waiting_for_a_valid_reading_does_not_activate_its_lot()
    {
        // El CSV fuera de orden: el rechazo llega antes que la lectura de un lote registrado que todavía no corre.
        await RegisterLot("L-2");
        var client = await Start();
        await Post(client, Decisions, Decision("D-1", "R-1", "rejected"));
        await WaitForDecisionOutcome();

        await Post(client, Reads, Read("R-1", "L-2"));

        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);
        var lot = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-2", Ct));
        Assert.Equal(LotStatus.Pending, lot.Status);
    }

    [Fact]
    public async Task A_release_of_a_valid_bin_changes_nothing()
    {
        await RegisterLot("L-1");
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-1"));

        await Post(client, Decisions, Decision("D-1", "R-1", "released"));

        await WaitForDecisionOutcome(ReceptionDecisionOutcome.WaitingForRead);
        Assert.Equal(ReceptionDecisionOutcome.Ignored, (await OnlyDecision()).Outcome);
        Assert.Equal(InboundBinStatus.Validated, (await Bin()).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_a_release_of_a_valid_bin_a_later_rejection_does_not_win(bool beforeTheReading)
    {
        await RegisterLot("L-1");
        var client = await Start();
        if (!beforeTheReading) await Post(client, Reads, Read("R-1", "L-1"));

        await Post(client, Decisions, Decision("D-1", "R-1", "released"));
        await Post(client, Decisions, Decision("D-2", "R-1", "rejected"));
        await WaitUntil(async () => await Query(db => db.ReceptionDecisions.CountAsync(Ct)) == 2);
        if (beforeTheReading) await Post(client, Reads, Read("R-1", "L-1"));

        // La primera vale: el operador presionó continuar y el bin entró a la línea.
        await WaitUntil(async () => await Query(db => db.ReceptionDecisions.CountAsync(
            d => d.Outcome == ReceptionDecisionOutcome.Ignored, Ct)) == 2);
        var bin = await Bin();
        Assert.Equal(InboundBinStatus.Validated, bin.Status);
        Assert.NotNull(bin.LotId);
        Assert.Equal(LotStatus.Active, (await Query(db => db.Lots.SingleAsync(Ct))).Status);
        // Liberar un bin validado no avisa: el aviso viene del rechazo que STR no aplicó.
        await WaitForWarning();
    }

    [Fact]
    public async Task A_release_with_an_unregistered_lot_is_recorded_as_taken_out_by_hand()
    {
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-NUEVO"));

        await Post(client, Decisions, Decision("D-1", "R-1", "released"));

        // Decisión del 22 de diciembre: se saca de la línea a mano, y STR no crea el lote.
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);
        Assert.False(await Query(db => db.Lots.AnyAsync(Ct)));
        var decision = await OnlyDecision();
        Assert.Equal(ReceptionDecisionOutcome.Applied, decision.Outcome);
        Assert.Contains("lote no registrado", decision.Note);
        await WaitForWarning();
        // El aviso de SignalR se pierde al recargar: la decisión queda a la vista en la vista Técnico.
        var noted = Assert.Single(await Query(db => new TraceabilityQueries(db).NotedDecisionsAsync(20, Ct)));
        Assert.Equal(("R-1", ReceptionDecisionOutcome.Applied), (noted.ReadRequestId, noted.Outcome));
    }

    // ---------- Lecturas del CSV: el operador dejó pasar el bin con STR caído ----------

    [Fact]
    public async Task A_resent_reading_of_an_unregistered_lot_registers_the_bin_released_in_that_lot()
    {
        await RegisterLot("L-OTRO");
        var client = await Start();
        await Post(client, Reads, Read("R-0", "L-OTRO"));

        var answer = await Json(await Post(client, Reads, ResentRead("R-1", "L-NUEVO")));

        // Su fruta ya está en la línea (decisión del 22 de diciembre): STR registra lo que manda el PLC.
        Assert.Equal("Lote no registrado", answer.GetProperty("reason").GetString());
        var bin = await Bin();
        Assert.Equal((InboundBinStatus.ReleasedFromCsv, InboundBin.FromPlcCsv), (bin.Status, bin.ReviewedBy));
        var lot = await Query(db => db.Lots.SingleAsync(l => l.Id == bin.LotId, Ct));
        // El lote no se activa: el bin pasó con STR caído, y activarlo ahora cambiaría el lote del Sizer.
        Assert.Equal(("L-NUEVO", LotStatus.Pending), (lot.Code, lot.Status));
        var status = await Json(await client.GetAsync($"{Reads}/{Station}/R-1", Ct));
        Assert.Equal("released", status.GetProperty("status").GetString());
        await WaitForWarning();

        // Queda contada aparte, para ver si esto pasa seguido.
        var csv = await Query(db => new TraceabilityQueries(db).CsvReadsAsync(20, DateTimeOffset.Parse("2026-12-20T00:00:00Z"), Ct));
        var only = Assert.Single(csv.Reads);
        Assert.Equal((1, 1, "R-1", "Lote no registrado"), (csv.Total, csv.Last30Days, only.RequestId, only.Reason));
    }

    [Fact]
    public async Task A_resent_no_read_is_registered_released_without_a_lot()
    {
        await RegisterLot("No read");
        var client = await Start();

        await Post(client, Reads, ResentRead("R-1", "No read"));

        var bin = await Bin();
        Assert.Equal((InboundBinStatus.ReleasedFromCsv, "", (long?)null), (bin.Status, bin.LotCode, bin.LotId));
        Assert.Equal("Código vacío", bin.ReviewReason);
        await WaitForWarning();
    }

    [Fact]
    public async Task A_resent_reading_of_a_closed_lot_is_linked_to_it_without_reopening_it()
    {
        await RegisterLot("L-CERRADO", closed: true);
        var client = await Start();

        await Post(client, Reads, ResentRead("R-1", "L-CERRADO"));

        var bin = await Bin();
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal((InboundBinStatus.ReleasedFromCsv, lot.Id, LotStatus.Closed), (bin.Status, bin.LotId!.Value, lot.Status));
    }

    [Fact]
    public async Task The_panel_release_of_a_bin_registered_from_the_csv_changes_nothing_and_does_not_warn()
    {
        var client = await Start();
        await Post(client, Decisions, Decision("D-1", "R-1", "released"));
        await WaitForDecisionOutcome();

        await Post(client, Reads, ResentRead("R-1", "L-NUEVO"));

        await WaitUntil(async () => (await OnlyDecision()).Outcome == ReceptionDecisionOutcome.Ignored);
        Assert.Equal(InboundBinStatus.ReleasedFromCsv, (await Bin()).Status);
        Assert.Contains("CSV", (await OnlyDecision()).Note);
        // La lectura del lote no registrado avisa una vez; la liberación del panel que esperaba no agrega otro aviso.
        await WaitForWarning();
        Assert.Equal(1, _probe.Flushed.Count(f => f == "warning"));
    }

    [Fact]
    public async Task A_resent_reading_of_a_registered_pending_lot_is_counted_and_does_not_activate_the_lot()
    {
        await RegisterLot("L-1");
        var client = await Start();

        var answer = await Json(await Post(client, Reads, ResentRead("R-1", "L-1")));

        Assert.Equal("valid", answer.GetProperty("decision").GetString());
        // Queda en su lote, contado como del CSV. El lote no se activa: con ActivateBatchesInSizer encendida, cambiaría el
        // lote que corre en el Sizer por un bin que pasó con STR caído.
        var bin = await Bin();
        Assert.Equal((InboundBinStatus.ReleasedFromCsv, (string?)null), (bin.Status, bin.ReviewReason));
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal((lot.Id, LotStatus.Pending), (bin.LotId!.Value, lot.Status));
        // STR lo habría validado: no avisa, solo lo cuenta. La lectura contesta en cuanto confirma, antes del flush de sus
        // avisos: hay que esperar a que salgan. Su «changed» sale en el mismo flush que saldría un aviso de más.
        await WaitUntil(() => Task.FromResult(_probe.Flushed.Contains("changed")));
        Assert.DoesNotContain("warning", _probe.Flushed);
    }

    // ---------- El PLC no recibió la respuesta de una lectura que STR sí guardó ----------

    [Fact]
    public async Task A_stored_reading_in_review_resent_from_the_csv_is_registered_as_released_by_hand()
    {
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-NUEVO"));
        Assert.Equal(InboundBinStatus.PendingReview, (await Bin()).Status);

        // La respuesta no le llegó al PLC, el operador aceptó el bin y la lectura volvió del CSV, dos veces.
        await Post(client, Reads, ResentRead("R-1", "L-NUEVO"));
        await Post(client, Reads, ResentRead("R-1", "L-NUEVO"));

        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.ReleasedFromCsv);
        var bin = await Bin();
        var lot = await Query(db => db.Lots.SingleAsync(l => l.Id == bin.LotId, Ct));
        Assert.Equal(("L-NUEVO", LotStatus.Pending, "Lote no registrado"), (lot.Code, lot.Status, bin.ReviewReason));
        // Una lectura y un solo registro del CSV, por muchos reenvíos que lleguen.
        Assert.Equal(2, await Query(db => db.Inbox.CountAsync(Ct)));
        await WaitForWarning();
    }

    [Fact]
    public async Task A_bin_rejected_for_a_panel_release_without_lot_is_registered_when_it_comes_back_from_the_csv()
    {
        var client = await Start();
        await Post(client, Reads, Read("R-1", "No read"));
        await Post(client, Decisions, Decision("D-1", "R-1", "released"));
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);

        await Post(client, Reads, ResentRead("R-1", "No read"));

        // El operador lo dejó pasar: su fruta entró, sin lote porque no tenía código.
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.ReleasedFromCsv);
        Assert.Null((await Bin()).LotId);
    }

    [Fact]
    public async Task A_bin_with_an_unregistered_lot_rejected_for_a_panel_release_comes_back_from_the_csv_in_its_lot()
    {
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-NUEVO"));
        await Post(client, Decisions, Decision("D-1", "R-1", "released"));
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);
        await WaitForWarning();
        var warningsBefore = _probe.Flushed.Count(f => f == "warning");

        await Post(client, Reads, ResentRead("R-1", "L-NUEVO"));

        // El operador lo dejó pasar: queda en el lote de su código, que STR crea sin activarlo, y avisa.
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.ReleasedFromCsv);
        var bin = await Bin();
        var lot = await Query(db => db.Lots.SingleAsync(l => l.Code == "L-NUEVO", Ct));
        Assert.Equal((lot.Id, LotStatus.Pending), (bin.LotId!.Value, lot.Status));
        await WaitUntil(() => Task.FromResult(_probe.Flushed.Count(f => f == "warning") > warningsBefore));
    }

    [Fact]
    public async Task A_stored_reading_of_a_closed_lot_resent_from_the_csv_is_linked_without_reopening_it()
    {
        await RegisterLot("L-CERRADO", closed: true);
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-CERRADO"));
        Assert.Equal("Lote ya cerrado", (await Bin()).ReviewReason);

        await Post(client, Reads, ResentRead("R-1", "L-CERRADO"));

        // Queda en su lote, que no se reabre ni se activa: con ActivateBatchesInSizer encendida cambiaría el lote del Sizer.
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.ReleasedFromCsv);
        var lot = await Query(db => db.Lots.SingleAsync(Ct));
        Assert.Equal((lot.Id, LotStatus.Closed), ((await Bin()).LotId!.Value, lot.Status));
    }

    [Fact]
    public async Task A_csv_record_whose_reading_has_no_bin_fails_instead_of_being_dropped()
    {
        // Su lectura no se procesó: el registro del CSV no puede quedar como procesado sin dejar rastro.
        await Start(processInbox: false);
        using var scope = _host!.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<TraceabilityService>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.OnStoredReadResentFromCsvAsync(Station, "R-1", DateTimeOffset.UtcNow, Ct));
        Assert.Contains("registrar el bin a mano", error.Message);
    }

    [Fact]
    public async Task A_stored_reading_that_is_valid_or_rejected_by_the_panel_does_not_change_when_resent()
    {
        await RegisterLot("L-1");
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-1"));
        await Post(client, Reads, Read("R-2", "L-NUEVO"));
        await Post(client, Decisions, Decision("D-2", "R-2", "rejected"));
        await WaitUntil(async () => await Query(db => db.InboundBins.CountAsync(b => b.Status == InboundBinStatus.Rejected, Ct)) == 1);

        await Post(client, Reads, ResentRead("R-1", "L-1"));
        await Post(client, Reads, ResentRead("R-2", "L-NUEVO"));
        await WaitUntil(async () => await Query(db => db.Inbox.CountAsync(m => m.ProcessedAt != null, Ct)) == 5);

        var statuses = await Query(db => db.InboundBins.OrderBy(b => b.Id).Select(b => b.Status).ToListAsync(Ct));
        Assert.Equal([InboundBinStatus.Validated, InboundBinStatus.Rejected], statuses);
        Assert.False(await Query(db => db.Lots.AnyAsync(l => l.Code == "L-NUEVO", Ct)));
    }

    [Fact]
    public async Task A_repeated_reading_of_a_valid_bin_the_panel_rejected_still_answers_valid()
    {
        await RegisterLot("L-1");
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-1"));
        await Post(client, Decisions, Decision("D-1", "R-1", "rejected"));
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);

        var again = await Json(await Post(client, Reads, Read("R-1", "L-1")));

        // Lo mismo que la primera vez: si contestara review, el PLC volvería a detener un bin ya decidido.
        Assert.Equal("valid", again.GetProperty("decision").GetString());
    }

    [Fact]
    public async Task A_decision_waiting_for_its_reading_shows_until_the_reading_comes()
    {
        var client = await Start();
        await Post(client, Decisions, Decision("D-1", "R-1", "rejected", @operator: "op-17"));
        await WaitForDecisionOutcome();

        var waiting = await Query(db => new TraceabilityQueries(db).WaitingDecisionsAsync(50, Ct));
        var only = Assert.Single(waiting.Decisions);
        Assert.Equal((1, "R-1", false, "op-17"), (waiting.Total, only.ReadRequestId, only.Released, only.Operator));

        await Post(client, Reads, Read("R-1", "L-NUEVO"));
        await WaitUntil(async () => (await Query(db => new TraceabilityQueries(db).WaitingDecisionsAsync(50, Ct))).Total == 0);
    }

    [Fact]
    public async Task A_second_decision_for_the_same_bin_does_not_overturn_the_first()
    {
        var client = await Start();
        await Post(client, Reads, Read("R-1", "L-NUEVO"));
        await Post(client, Decisions, Decision("D-1", "R-1", "rejected"));
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);

        await Post(client, Decisions, Decision("D-2", "R-1", "released"));

        await WaitUntil(async () => await Query(db => db.ReceptionDecisions.CountAsync(
            d => d.Outcome == ReceptionDecisionOutcome.Ignored, Ct)) == 1);
        Assert.Equal(InboundBinStatus.Rejected, (await Bin()).Status);
        await WaitForWarning();
    }

    [Fact]
    public async Task A_repeated_decision_creates_nothing_new_and_a_reused_id_is_refused()
    {
        var client = await Start(processInbox: false);

        await Post(client, Decisions, Decision("D-1", "R-1", "released"));
        var again = await Post(client, Decisions, Decision("D-1", "R-1", "released"));
        var reused = await Post(client, Decisions, Decision("D-1", "R-1", "rejected"));

        Assert.True((await Json(again)).GetProperty("duplicate").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(1, await Query(db => db.Inbox.CountAsync(Ct)));
    }

    // ---------- «No read» ----------

    [Fact]
    public async Task No_read_is_a_failed_reading_that_the_panel_cannot_release_into_a_lot()
    {
        await RegisterLot("No read");
        var client = await Start();

        var answer = await Json(await Post(client, Reads, Read("R-1", "No read")));

        // Aunque hubiera un lote que se llamara así: «No read» es una lectura fallida, no un código.
        Assert.Equal("review", answer.GetProperty("decision").GetString());
        Assert.Equal("Código vacío", answer.GetProperty("reason").GetString());

        await Post(client, Decisions, Decision("D-1", "R-1", "released"));

        // Liberado sin lote registrado: se saca de la línea a mano, y STR lo registra rechazado, sin lote.
        await WaitUntil(async () => (await Bin()).Status == InboundBinStatus.Rejected);
        Assert.Null((await Bin()).LotId);
        Assert.Contains("sin código de lote", (await OnlyDecision()).Note);
        await WaitForWarning();
    }

    // ---------- requestId como número ----------

    [Fact]
    public async Task A_numeric_request_id_is_the_same_request_as_its_text()
    {
        await RegisterLot("L-1");
        var client = await Start();

        Assert.Equal("valid", (await Json(await Post(client, Reads, Read(123, "L-1")))).GetProperty("decision").GetString());
        var again = await Post(client, Reads, Read("123", "L-1"));
        var weight = await Post(client, Weights, JsonSerializer.Serialize(new
        {
            requestId = 124, station = Station, readRequestId = 123, netWeightKg = 401.5m,
            occurredAt = "2026-12-19T08:15:41-07:00",
        }));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, weight.StatusCode);
        Assert.Equal("123", (await Bin("123")).RequestId);
        await WaitUntil(async () => (await Bin("123")).NetWeightKg == 401.5m);
    }

    // ---------- Bin de salida con su salida ----------

    [Fact]
    public async Task An_outbound_bin_goes_to_the_oldest_pack_without_bin_of_the_outlet_the_plc_sends()
    {
        var client = await Start();
        using (var scope = _host!.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<TraceabilityService>();
            // Dos packs sin bin en la salida 4 y uno en la 3: el bin va al más antiguo de su salida, no al más nuevo ni a
            // uno de otra salida.
            foreach (var (packId, outlet) in new[] { (1L, 3), (2L, 4), (3L, 4) })
                await service.OnPackCompleteAsync(new PackCompleted("guid-1", packId, outlet, $"BF{outlet}", "Producto", 10,
                    2m, [new PackLotData(7, "L-1", 10, 2m)]), DateTimeOffset.UtcNow, Ct);
            await scope.ServiceProvider.GetRequiredService<StrDbContext>().SaveChangesAsync(Ct);
        }

        var response = await Post(client, OutboundBins, JsonSerializer.Serialize(new
        {
            requestId = 45, station = "binfiller-4", outletId = 4, binCode = "BIN-0001", netWeightKg = 402.7m,
            occurredAt = "2026-12-19T09:02:10-07:00",
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await WaitUntil(async () => await Query(db => db.OutboundBins.AnyAsync(b => b.PackId != null, Ct)));

        // El segundo bin no toma el pack que ya tiene bin: va al siguiente de la misma salida.
        await Post(client, OutboundBins, JsonSerializer.Serialize(new
        {
            requestId = 46, station = "binfiller-4", outletId = 4, binCode = "BIN-0002", netWeightKg = 398.1m,
            occurredAt = "2026-12-19T09:12:10-07:00",
        }));
        await WaitUntil(async () => await Query(db => db.OutboundBins.CountAsync(b => b.PackId != null, Ct)) == 2);

        var bins = await Query(db => db.OutboundBins.Include(b => b.Pack).OrderBy(b => b.Id)
            .Select(b => new { b.BinCode, b.OutletId, b.Pack!.SizerPackId, b.NetWeightKg }).ToListAsync(Ct));
        Assert.Equal(("BIN-0001", 4, 2L, 402.7m), (bins[0].BinCode, bins[0].OutletId, bins[0].SizerPackId, bins[0].NetWeightKg!.Value));
        Assert.Equal(("BIN-0002", 4, 3L, 398.1m), (bins[1].BinCode, bins[1].OutletId, bins[1].SizerPackId, bins[1].NetWeightKg!.Value));
    }

    [Fact]
    public async Task A_resent_outbound_bin_creates_nothing_new_and_a_reused_id_is_refused()
    {
        var client = await Start(processInbox: false);
        string Outbound(int outletId) => JsonSerializer.Serialize(new
        {
            requestId = 45, station = "binfiller-3", outletId, binCode = "BIN-0001", netWeightKg = 402.7m,
            occurredAt = "2026-12-19T09:02:10-07:00",
        });

        await Post(client, OutboundBins, Outbound(3));
        var again = await Post(client, OutboundBins, Outbound(3));
        var reused = await Post(client, OutboundBins, Outbound(4));

        Assert.True((await Json(again)).GetProperty("duplicate").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(1, await Query(db => db.Inbox.CountAsync(Ct)));
    }

    // ---------- Requests mal formados ----------

    [Theory]
    [InlineData(Decisions, """{"requestId":"D-1","station":"recepcion-1","readRequestId":"R-1","decision":"liberado","occurredAt":"2026-12-19T08:16:02-07:00"}""", "decision es released o rejected")]
    [InlineData(Decisions, """{"requestId":"D-1","station":"recepcion-1","decision":"released","occurredAt":"2026-12-19T08:16:02-07:00"}""", "Falta readRequestId.")]
    [InlineData(Decisions, """{"requestId":"D-1","station":"recepcion-1","readRequestId":"R-1","decision":"released"}""", "Falta occurredAt.")]
    [InlineData(Decisions, """{"requestId":1.5,"station":"recepcion-1","readRequestId":"R-1","decision":"released","occurredAt":"2026-12-19T08:16:02-07:00"}""", "número entero")]
    [InlineData(OutboundBins, """{"requestId":"O-1","station":"binfiller-3","binCode":"BIN-1","occurredAt":"2026-12-19T09:02:10-07:00"}""", "outletId es un número mayor que 0.")]
    [InlineData(OutboundBins, """{"requestId":"O-1","station":"binfiller-3","outletId":3,"occurredAt":"2026-12-19T09:02:10-07:00"}""", "Falta binCode.")]
    [InlineData(OutboundBins, """{"requestId":"O-1","station":"binfiller-3","outletId":3,"binCode":"BIN-1","netWeightKg":0,"occurredAt":"2026-12-19T09:02:10-07:00"}""", "mayor que 0")]
    public async Task A_malformed_request_is_refused_recorded_and_not_stored(string path, string body, string reason)
    {
        var client = await Start(processInbox: false);

        var response = await Post(client, path, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, (await Json(response)).GetProperty("error").GetString());
        Assert.Equal($"POST {path}", Assert.Single(await _rejections.RecentAsync(50, Ct)).Endpoint);
        Assert.Equal(0, await Query(db => db.Inbox.CountAsync(Ct)));
    }
}
