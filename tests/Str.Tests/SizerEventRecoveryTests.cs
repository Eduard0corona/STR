using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Infrastructure.Messaging;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// Recuperación de eventos del Sizer con el inbox real. El Sizer falso guarda los eventos que «tiene» y registra
/// qué rangos le pidieron, para comprobar que STR no pide de más ni deja huecos, sobre todo cuando el Sizer reinicia
/// su numeración.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class SizerEventRecoveryTests(PostgresFixture pg) : IAsyncLifetime
{
    private const string Event = "BatchChange";
    private static readonly CancellationToken Ct = CancellationToken.None;

    // Antes y después de un reinicio de la numeración, el mismo id es otro evento: cambia su EventTime.
    private const string BeforeReset = "2026-12-01T08:00:00";
    private const string AfterReset = "2026-12-02T08:00:00";

    private readonly FakeSizerEvents _sizer = new();

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static string Json(long id, string time) =>
        $$$"""{"Id":{{{id}}},"EventName":"{{{Event}}}","EventTime":"{{{time}}}","EventArgs":{"BatchId":"7"}}""";

    /// <summary>Eventos que llegaron por callback, en este orden.</summary>
    private async Task Received(string time, params long[] ids)
    {
        await using var db = pg.CreateContext();
        var ingestor = new SizerEventIngestor(new EfInbox(db));
        foreach (var id in ids) await ingestor.IngestAsync(Json(id, time), Ct);
    }

    private async Task<int> Recover(int batchSize = SizerEventRecovery.DefaultBatchSize)
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);
        return await new SizerEventRecovery(_sizer, inbox, new SizerEventIngestor(inbox), batchSize).RecoverAsync(Event, Ct);
    }

    /// <summary>Lo que hace el worker antes de suscribirse.</summary>
    private async Task EnsureStart()
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);
        await new SizerEventRecovery(_sizer, inbox, new SizerEventIngestor(inbox)).EnsureStartAsync(Event, Ct);
    }

    private async Task<long?> Cursor()
    {
        await using var db = pg.CreateContext();
        return (await new EfInbox(db).GetRecoveryCursorAsync(SizerEventIngestor.Source, Event, Ct))?.LastSequence;
    }

    private async Task<long[]> StoredIds()
    {
        await using var db = pg.CreateContext();
        return await db.Inbox.Where(m => m.EventType == Event).OrderBy(m => m.SourceSequence)
            .Select(m => m.SourceSequence!.Value).ToArrayAsync(Ct);
    }

    private async Task<int> Stored()
    {
        await using var db = pg.CreateContext();
        return await db.Inbox.CountAsync(m => m.EventType == Event, Ct);
    }

    [Fact]
    public async Task First_time_asks_for_nothing()
    {
        _sizer.Has(AfterReset, 1, 2, 3);

        Assert.Equal(0, await Recover());

        Assert.Empty(_sizer.Requests);
    }

    [Fact]
    public async Task The_starting_point_is_the_last_id_in_the_sizer_and_is_saved_only_once()
    {
        _sizer.Has(AfterReset, 1, 2, 3);

        await EnsureStart();
        _sizer.Has(AfterReset, 4);
        await EnsureStart();

        Assert.Equal(3, await Cursor());
        Assert.Equal(1, _sizer.LastIdCalls);
    }

    [Fact]
    public async Task With_events_already_received_the_cursor_starts_at_the_last_one_without_asking_the_sizer()
    {
        // Una instalación de antes de este cursor: sigue desde el último recibido, como antes.
        await Received(AfterReset, 7);
        _sizer.Has(AfterReset, 7, 8);

        await EnsureStart();

        Assert.Equal(7, await Cursor());
        Assert.Equal(0, _sizer.LastIdCalls);
    }

    [Fact]
    public async Task Without_any_callback_it_recovers_from_the_starting_point_and_nothing_before_it()
    {
        // El callback nunca llegó: lo que el Sizer generó desde la suscripción solo entra por la recuperación.
        _sizer.Has(AfterReset, 1, 2, 3);
        await EnsureStart();
        _sizer.Has(AfterReset, 4, 5);

        Assert.Equal(2, await Recover());

        // El Sizer falso incluye el extremo: el 3 pasó antes de la suscripción y no entra.
        Assert.Equal(new[] { 4L, 5L }, await StoredIds());

        // La siguiente sigue desde donde terminó esta.
        _sizer.Has(AfterReset, 6);
        Assert.Equal(1, await Recover());
        Assert.Equal(new[] { (3L, 5L), (5L, 6L) }, _sizer.Requests);
    }

    [Fact]
    public async Task A_sizer_without_events_of_that_type_is_not_asked_for_events_until_it_has_one()
    {
        // El Sizer falso responde -1 a GetLastEventId mientras no tiene eventos de ese tipo.
        await EnsureStart();
        Assert.Equal(0, await Cursor());

        Assert.Equal(0, await Recover());
        Assert.Equal(0, await Recover());
        Assert.Empty(_sizer.Requests);

        _sizer.Has(AfterReset, 1);
        Assert.Equal(1, await Recover());
        Assert.Equal(new[] { 1L }, await StoredIds());
    }

    [Fact]
    public async Task A_callback_before_the_first_recovery_does_not_hide_the_events_before_it()
    {
        // Del 4 al 6 pasaron mientras STR se suscribía, y el callback solo entregó el 7.
        _sizer.Has(AfterReset, 1, 2, 3);
        await EnsureStart();
        _sizer.Has(AfterReset, 4, 5, 6, 7);
        await Received(AfterReset, 7);

        Assert.Equal(3, await Recover());

        Assert.Equal(new[] { (3L, 7L) }, _sizer.Requests);
        Assert.Equal(new[] { 4L, 5L, 6L, 7L }, await StoredIds());
    }

    [Fact]
    public async Task When_the_callback_comes_back_the_events_since_the_last_recovery_are_still_recovered()
    {
        // Con el callback bloqueado la recuperación llegó al 3. Abren el firewall y el primer callback trae el 6.
        _sizer.Has(AfterReset, 1);
        await EnsureStart();
        _sizer.Has(AfterReset, 2, 3);
        Assert.Equal(2, await Recover());
        _sizer.Has(AfterReset, 4, 5, 6);
        await Received(AfterReset, 6);

        Assert.Equal(2, await Recover());

        Assert.Equal(new[] { (1L, 3L), (3L, 6L) }, _sizer.Requests);
        Assert.Equal(new[] { 2L, 3L, 4L, 5L, 6L }, await StoredIds());
    }

    [Fact]
    public async Task What_the_callback_delivered_without_gaps_is_not_asked_again()
    {
        // Con el callback bien, la recuperación no le pide al Sizer lo que ya llegó.
        _sizer.Has(AfterReset, 1);
        await EnsureStart();
        _sizer.Has(AfterReset, 2, 3);
        await Received(AfterReset, 2, 3);

        Assert.Equal(0, await Recover());
        Assert.Empty(_sizer.Requests);

        _sizer.Has(AfterReset, 4);
        Assert.Equal(1, await Recover());
        Assert.Equal(new[] { (3L, 4L) }, _sizer.Requests);
    }

    [Fact]
    public async Task What_the_callback_delivered_while_waiting_for_GetEvents_still_counts_next_time()
    {
        // Con fruta corriendo, el callback entrega el 4 mientras la recuperación espera su turno para pedir el 2 y el 3.
        _sizer.Has(AfterReset, 1);
        await EnsureStart();
        _sizer.Has(AfterReset, 2, 3);
        _sizer.DuringGetEvents = async () =>
        {
            _sizer.Has(AfterReset, 4);
            await Received(AfterReset, 4);
        };
        Assert.Equal(2, await Recover());
        _sizer.DuringGetEvents = null;

        _sizer.Has(AfterReset, 5);
        await Received(AfterReset, 5);
        Assert.Equal(0, await Recover());

        // La segunda no le pide nada al Sizer: el 4 y el 5 ya llegaron por el callback.
        Assert.Equal(new[] { (1L, 3L) }, _sizer.Requests);
    }

    [Fact]
    public async Task A_reset_moves_the_mark_so_the_old_numbering_delivered_by_callback_stops_counting()
    {
        // Del 2 al 6 llegaron por callback en la numeración vieja. El Sizer reinicia, y los nuevos 4 al 8 se piden.
        _sizer.Has(BeforeReset, 1);
        await EnsureStart();
        _sizer.Has(BeforeReset, 2, 3, 4, 5, 6);
        await Received(BeforeReset, 2, 3, 4, 5, 6);
        Assert.Equal(0, await Recover());

        _sizer.Has(AfterReset, 1, 2, 3);
        Assert.Equal(3, await Recover());
        _sizer.Has(AfterReset, 4, 5, 6, 7, 8);
        Assert.Equal(5, await Recover());

        Assert.Equal(new[] { (0L, 3L), (3L, 8L) }, _sizer.Requests);
        Assert.Equal(13, await Stored());
    }

    [Fact]
    public async Task Events_of_an_old_numbering_do_not_count_as_delivered()
    {
        // Del 4 al 6 de la numeración vieja ya estaban en el inbox. Tras el reinicio, los nuevos 4 al 6 se piden igual.
        await Received(BeforeReset, 4, 5, 6);
        _sizer.Has(BeforeReset, 4, 5, 6);
        await EnsureStart();
        _sizer.Has(AfterReset, 1, 2, 3);
        Assert.Equal(3, await Recover());

        _sizer.Has(AfterReset, 4, 5, 6, 7, 8);
        Assert.Equal(5, await Recover());

        Assert.Equal(new[] { (0L, 3L), (3L, 8L) }, _sizer.Requests);
        Assert.Equal(11, await Stored());
    }

    [Fact]
    public async Task If_GetEvents_left_out_its_ends_the_last_event_would_wait_for_the_next_one_but_not_be_skipped()
    {
        // T2 sigue abierta (la prueba del simulador indica que sí los incluye). Si no los incluyera, el último evento
        // no vendría en la respuesta: el cursor no lo salta, y entra cuando el Sizer genera el siguiente.
        _sizer.Has(AfterReset, 1);
        await EnsureStart();
        _sizer.Has(AfterReset, 2, 3);
        _sizer.ExcludesEnds = true;
        Assert.Equal(1, await Recover());
        Assert.Equal(new[] { 2L }, await StoredIds());

        _sizer.Has(AfterReset, 4);
        Assert.Equal(1, await Recover());
        _sizer.Has(AfterReset, 5);
        Assert.Equal(1, await Recover());

        Assert.Equal(new[] { 2L, 3L, 4L }, await StoredIds());
    }

    [Fact]
    public async Task A_reset_after_the_starting_point_asks_from_zero_and_keeps_every_event()
    {
        _sizer.Has(BeforeReset, 8, 9, 10);
        await EnsureStart();
        _sizer.Has(AfterReset, 1, 2);

        Assert.Equal(2, await Recover());

        Assert.Equal(new[] { (0L, 2L) }, _sizer.Requests);
        Assert.Equal(new[] { 1L, 2L }, await StoredIds());
    }

    [Fact]
    public async Task Asks_from_the_last_received_event_up_to_the_last_one_in_the_sizer()
    {
        await Received(BeforeReset, 8, 9, 10);
        _sizer.Has(BeforeReset, 8, 9, 10, 11, 12);

        Assert.Equal(2, await Recover());

        Assert.Equal(new[] { (10L, 12L) }, _sizer.Requests);
    }

    [Fact]
    public async Task Up_to_date_asks_for_nothing()
    {
        await Received(BeforeReset, 8, 9, 10);
        _sizer.Has(BeforeReset, 8, 9, 10);

        Assert.Equal(0, await Recover());

        Assert.Empty(_sizer.Requests);
    }

    [Fact]
    public async Task After_a_reset_asks_from_zero_once_and_then_follows_the_new_numbering()
    {
        // Antes del reinicio el Sizer iba en 5000.
        await Received(BeforeReset, 4999, 5000);
        _sizer.Has(AfterReset, 1, 2, 3);

        Assert.Equal(3, await Recover());

        // En la siguiente sincronización la numeración nueva sigue por debajo de 5000: no se vuelve a pedir desde 0.
        _sizer.Has(AfterReset, 4, 5);
        Assert.Equal(2, await Recover());

        Assert.Equal(new[] { (0L, 3L), (3L, 5L) }, _sizer.Requests);
        Assert.Equal(7, await Stored());
    }

    [Fact]
    public async Task After_a_reset_the_new_numbering_passing_the_old_maximum_leaves_no_gap()
    {
        // La numeración vieja llegó a 5000; tras el reinicio, STR recibió hasta el 4900 de la nueva y se cayó.
        await Received(BeforeReset, 5000);
        await Received(AfterReset, 4899, 4900);
        _sizer.Has(AfterReset, 4899, 4900, 4950, 4999, 5000, 5001, 6000);

        Assert.Equal(5, await Recover());

        // Con el tramo por omisión (200): después del 5001 no hay ids hasta el 6000, y los tramos sin nada nuevo se
        // vuelven a pedir desde el 5001 con el doble de ids hasta alcanzarlo.
        Assert.Equal(new[] { (4900L, 5100L), (5001L, 5201L), (5001L, 5401L), (5001L, 5801L), (5001L, 6000L) }, _sizer.Requests);
        Assert.Contains(6000L, await StoredIds());
        Assert.Equal(6000, await Cursor());
    }

    [Fact]
    public async Task A_long_gap_is_asked_in_batches_and_every_event_is_kept()
    {
        // Una caída larga: 1000 eventos pendientes. Ninguna llamada pide más de 100 ids.
        await Received(BeforeReset, 10);
        _sizer.Has(BeforeReset, Enumerable.Range(10, 1001).Select(i => (long)i).ToArray());

        Assert.Equal(1000, await Recover(batchSize: 100));

        Assert.All(_sizer.Requests, r => Assert.True(r.To - r.From <= 100, $"{r.From}-{r.To}"));
        Assert.Equal(10, _sizer.Requests.Count);
        Assert.Equal(Enumerable.Range(10, 1001).Select(i => (long)i), await StoredIds());
        Assert.Equal(1010, await Cursor());
    }

    [Fact]
    public async Task A_batch_that_fails_keeps_what_the_earlier_batches_recovered()
    {
        // Si el Sizer no responde a mitad del hueco, lo recuperado hasta ahí queda guardado con su cursor, y la siguiente
        // sincronización sigue desde ese punto sin volver a pedirlo.
        await Received(BeforeReset, 10);
        _sizer.Has(BeforeReset, Enumerable.Range(10, 301).Select(i => (long)i).ToArray());
        _sizer.FailOnRequest = 2;

        await Assert.ThrowsAsync<HttpRequestException>(() => Recover(batchSize: 100));
        Assert.Equal(110, await Cursor());
        Assert.Equal(101, await Stored());

        _sizer.FailOnRequest = null;
        _sizer.Requests.Clear();
        Assert.Equal(200, await Recover(batchSize: 100));
        Assert.Equal((110L, 210L), _sizer.Requests[0]);
        Assert.Equal(301, await Stored());
    }

    [Fact]
    public async Task A_cut_short_response_moves_the_cursor_only_to_what_came_and_loses_nothing()
    {
        // Si el Sizer recortara la respuesta (por cantidad o por tamaño), el cursor no puede saltar al extremo del tramo:
        // los ids que no vinieron se piden en el siguiente.
        await Received(BeforeReset, 10);
        _sizer.Has(BeforeReset, Enumerable.Range(10, 301).Select(i => (long)i).ToArray());
        _sizer.MaxEventsPerResponse = 40;

        Assert.Equal(300, await Recover(batchSize: 100));

        Assert.Equal(Enumerable.Range(10, 301).Select(i => (long)i), await StoredIds());
        Assert.Equal(310, await Cursor());
    }

    [Fact]
    public async Task A_batch_that_comes_back_empty_is_asked_again_without_skipping_ids()
    {
        // Un tramo que responde vacío (un error pasajero del Sizer) no mueve el cursor: se vuelve a pedir desde el mismo id,
        // con más ids, y no se pierde ningún evento.
        await Received(BeforeReset, 10);
        _sizer.Has(BeforeReset, Enumerable.Range(10, 301).Select(i => (long)i).ToArray());
        _sizer.EmptyOnRequest = 2;

        Assert.Equal(300, await Recover(batchSize: 100));

        Assert.Equal((110L, 210L), _sizer.Requests[1]);
        Assert.Equal((110L, 310L), _sizer.Requests[2]);
        Assert.Equal(Enumerable.Range(10, 301).Select(i => (long)i), await StoredIds());
    }

    [Fact]
    public async Task A_jump_in_the_ids_longer_than_a_batch_does_not_stop_the_recovery()
    {
        // Si la numeración saltara (ids que no son seguidos), los tramos vacíos crecen hasta alcanzar el siguiente id.
        await Received(BeforeReset, 10);
        var ids = Enumerable.Range(10, 41).Concat(Enumerable.Range(1000, 51)).Select(i => (long)i).ToArray();
        _sizer.Has(BeforeReset, ids);

        Assert.Equal(91, await Recover(batchSize: 100));

        Assert.Equal(ids, await StoredIds());
        Assert.Equal(1050, await Cursor());
        Assert.All(_sizer.Requests, r => Assert.True(r.To - r.From <= 1600, $"{r.From}-{r.To}"));
    }

    [Fact]
    public async Task With_ends_left_out_every_batch_still_reaches_the_events_at_its_edges()
    {
        // Si GetEvents dejara fuera sus extremos (T2), el siguiente tramo empieza un id antes del extremo del anterior.
        await Received(BeforeReset, 10);
        _sizer.Has(BeforeReset, Enumerable.Range(10, 101).Select(i => (long)i).ToArray());
        _sizer.ExcludesEnds = true;

        await Recover(batchSize: 10);

        // Todos menos el último, que espera al siguiente evento, como con una sola llamada.
        Assert.Equal(Enumerable.Range(10, 100).Select(i => (long)i), await StoredIds());
    }

    [Fact]
    public async Task After_a_reset_a_long_new_numbering_is_asked_in_batches_from_zero()
    {
        await Received(BeforeReset, 5000);
        _sizer.Has(AfterReset, Enumerable.Range(1, 250).Select(i => (long)i).ToArray());

        Assert.Equal(250, await Recover(batchSize: 100));

        Assert.Equal((0L, 100L), _sizer.Requests[0]);
        Assert.Equal(250, await Cursor());
        // La siguiente sincronización sigue la numeración nueva: no vuelve a pedir desde 0.
        _sizer.Requests.Clear();
        _sizer.Has(AfterReset, 251);
        Assert.Equal(1, await Recover(batchSize: 100));
        Assert.Equal(new[] { (250L, 251L) }, _sizer.Requests);
    }

    [Fact]
    public async Task A_response_in_descending_order_leaves_the_cursor_on_the_highest_event()
    {
        await Received(BeforeReset, 10);
        _sizer.Has(BeforeReset, 10, 11, 12, 13);
        _sizer.Descending = true;

        Assert.Equal(3, await Recover());

        // La siguiente sincronización sigue desde el 13, no vuelve a pedir desde el 10.
        _sizer.Has(BeforeReset, 14);
        Assert.Equal(1, await Recover());

        Assert.Equal(new[] { (10L, 13L), (13L, 14L) }, _sizer.Requests);
    }

    /// <summary>Sizer falso: responde GetLastEventId y GetEvents con los eventos que se le dieron.</summary>
    private sealed class FakeSizerEvents : ISizerEventGateway
    {
        private readonly List<(long Id, string Time)> _events = [];

        public List<(long From, long To)> Requests { get; } = [];

        public int LastIdCalls { get; private set; }

        /// <summary>Responder del más nuevo al más viejo: el orden de GetEvents no está confirmado.</summary>
        public bool Descending { get; set; }

        /// <summary>Dejar fuera los extremos del rango: no está confirmado que GetEvents los incluya (T2).</summary>
        public bool ExcludesEnds { get; set; }

        /// <summary>La petición de GetEvents número n (desde 1) falla como un Sizer que no responde.</summary>
        public int? FailOnRequest { get; set; }

        /// <summary>La petición de GetEvents número n (desde 1) responde una lista vacía.</summary>
        public int? EmptyOnRequest { get; set; }

        /// <summary>Recorta cada respuesta a los primeros n eventos, como un Sizer que limitara la cantidad.</summary>
        public int? MaxEventsPerResponse { get; set; }

        /// <summary>Lo que pasa mientras STR espera la respuesta de GetEvents, por ejemplo un callback que llega.</summary>
        public Func<Task>? DuringGetEvents { get; set; }

        public void Has(string time, params long[] ids) => _events.AddRange(ids.Select(id => (id, time)));

        public Task<bool> SubscribeAsync(string eventName, string callbackUri, CancellationToken ct) => Task.FromResult(true);

        public Task<bool> UnsubscribeAsync(string eventName, string callbackUri, CancellationToken ct) => Task.FromResult(true);

        // El último id es el del evento más reciente, que después de un reinicio puede ser menor que los anteriores.
        public Task<long> GetLastEventIdAsync(string eventName, CancellationToken ct)
        {
            LastIdCalls++;
            return Task.FromResult(_events.Count == 0 ? -1 : _events[^1].Id);
        }

        public async Task<string> GetEventsJsonAsync(string eventName, long from, long to, CancellationToken ct)
        {
            Requests.Add((from, to));
            if (Requests.Count == FailOnRequest) throw new HttpRequestException("El Sizer no respondió.");
            if (Requests.Count == EmptyOnRequest) return "[]";
            // El Sizer responde con lo que tenía al recibir la petición.
            var snapshot = _events.ToList();
            if (DuringGetEvents is not null) await DuringGetEvents();
            // Solo los eventos de la numeración vigente: la del evento más reciente.
            var current = snapshot[^1].Time;
            var selected = snapshot.Where(e => e.Time == current
                && (ExcludesEnds ? e.Id > from && e.Id < to : e.Id >= from && e.Id <= to));
            if (MaxEventsPerResponse is { } max) selected = selected.Take(max);
            if (Descending) selected = selected.Reverse();
            var events = selected.Select(e => Json(e.Id, e.Time));
            return "[" + string.Join(",", events) + "]";
        }
    }
}
