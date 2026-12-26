using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Str.Api.Workers;
using Str.Application.Abstractions;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// Lo que el worker de suscripción le dice al estado del dashboard, con el inbox real y un Sizer falso. Es lo que
/// distingue un callback bloqueado (los eventos solo entran por la recuperación) de un arranque normal.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class SizerSubscriptionWorkerTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);
    private static readonly string[] Events = ["BatchChange", "BatchChangeStarted"];

    private readonly FakeTimeProvider _time = new(T0);
    private readonly ManySizerEvents _sizer = new();
    private ServiceProvider _services = null!;
    private SizerConnectionStatus _status = null!;

    public Task InitializeAsync()
    {
        _status = new SizerConnectionStatus(_time);
        _services = new ServiceCollection()
            .AddDbContext<StrDbContext>(o => o.UseNpgsql(pg.ConnectionString))
            .AddScoped<IInbox>(sp => new EfInbox(sp.GetRequiredService<StrDbContext>()))
            .AddScoped<SizerEventIngestor>()
            .AddScoped<SizerEventRecovery>()
            .AddSingleton<ISizerEventGateway>(_sizer)
            .BuildServiceProvider();
        return pg.ResetAsync();
    }

    public async Task DisposeAsync() => await _services.DisposeAsync();

    private SizerSubscriptionWorker Worker() => new(
        _services.GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new SizerOptions
        {
            SubscribeOnStartup = true,
            CallbackUrl = "http://172.16.50.130:5080/integrations/sizer/events",
            Events = Events,
        }),
        _status,
        NullLogger<SizerSubscriptionWorker>.Instance);

    /// <summary>Lo que llegó por el callback antes: deja el cursor de la recuperación.</summary>
    private async Task Received(string eventName, long id)
    {
        await using var db = pg.CreateContext();
        await new SizerEventIngestor(new EfInbox(db)).IngestAsync(ManySizerEvents.Json(eventName, id), Ct);
    }

    [Fact]
    public async Task The_first_sync_catches_up_without_blaming_the_callback_and_a_later_one_that_adds_events_does()
    {
        foreach (var e in Events)
        {
            await Received(e, 1);
            _sizer.Has(e, 1, 2, 3);
        }
        var worker = Worker();

        // Primera sincronización de la corrida: los dos eventos traen lo que pasó con STR abajo.
        await worker.SyncAsync(Ct);
        Assert.Null(_status.Snapshot().LastLateRecoveryAt);
        Assert.Equal(Events.Order(), _status.Snapshot().Subscriptions.Where(s => s.Accepted).Select(s => s.EventName));

        // Con el callback bien, la siguiente no agrega nada.
        _time.Advance(TimeSpan.FromMinutes(10));
        await worker.SyncAsync(Ct);
        Assert.Null(_status.Snapshot().LastLateRecoveryAt);

        // Con el callback bloqueado, lo que generó el Sizer después solo entra por la recuperación.
        _sizer.Has("BatchChange", 4, 5);
        _time.Advance(TimeSpan.FromMinutes(10));
        await worker.SyncAsync(Ct);
        Assert.Equal(T0.AddMinutes(20), _status.Snapshot().LastLateRecoveryAt);
    }

    [Fact]
    public async Task What_the_first_batches_recovered_is_reported_even_if_a_later_batch_fails()
    {
        // El callback está bloqueado y el Sizer no responde al segundo tramo: los 200 del primero ya entraron, y la vista
        // Técnico tiene que decir que llegaron por la recuperación.
        foreach (var e in Events)
        {
            await Received(e, 1);
            _sizer.Has(e, 1);
        }
        var worker = Worker();
        await worker.SyncAsync(Ct);

        _sizer.Has("BatchChange", Enumerable.Range(2, 449).Select(i => (long)i).ToArray());
        _sizer.FailAtGetEventsCall = _sizer.GetEventsCalls + 2;
        _time.Advance(TimeSpan.FromMinutes(10));

        await Assert.ThrowsAsync<HttpRequestException>(() => worker.SyncAsync(Ct));

        Assert.Equal(T0.AddMinutes(10), _status.Snapshot().LastLateRecoveryAt);
        await using var db = pg.CreateContext();
        Assert.Equal(201, await db.Inbox.CountAsync(m => m.EventType == "BatchChange", Ct));
    }

    [Fact]
    public async Task With_the_callback_blocked_since_the_first_run_events_still_arrive_and_the_status_says_how()
    {
        // Instalación nueva con el firewall bloqueando el callback: el inbox nunca recibe nada por ahí.
        foreach (var e in Events) _sizer.Has(e, 1, 2);
        var worker = Worker();

        await worker.SyncAsync(Ct);
        Assert.Null(_status.Snapshot().LastLateRecoveryAt);

        _sizer.Has("BatchChange", 3);
        _time.Advance(TimeSpan.FromMinutes(10));
        await worker.SyncAsync(Ct);

        await using var db = pg.CreateContext();
        var stored = await db.Inbox.Select(m => new { m.EventType, m.SourceSequence }).ToListAsync(Ct);
        // Solo lo que pasó después de la primera suscripción.
        Assert.Equal(new { EventType = "BatchChange", SourceSequence = (long?)3 }, Assert.Single(stored));
        Assert.Equal(T0.AddMinutes(10), _status.Snapshot().LastLateRecoveryAt);
    }

    [Fact]
    public async Task The_starting_point_is_taken_before_subscribing_so_an_event_during_the_subscription_is_not_lost()
    {
        // Instalación nueva con el callback bloqueado: el Sizer genera el BatchChange 3 justo cuando STR se suscribe.
        foreach (var e in Events) _sizer.Has(e, 1, 2);
        _sizer.OnSubscribe = name => { if (name == "BatchChange") _sizer.Has(name, 3); };

        await Worker().SyncAsync(Ct);

        await using var db = pg.CreateContext();
        var stored = await db.Inbox.Select(m => new { m.EventType, m.SourceSequence }).ToListAsync(Ct);
        Assert.Equal(new { EventType = "BatchChange", SourceSequence = (long?)3 }, Assert.Single(stored));
    }

    /// <summary>Sizer falso con varios eventos: cada uno con su numeración.</summary>
    private sealed class ManySizerEvents : ISizerEventGateway
    {
        private readonly Dictionary<string, List<long>> _events = new();

        public static string Json(string eventName, long id) =>
            $$$"""{"Id":{{{id}}},"EventName":"{{{eventName}}}","EventTime":"2026-12-08T07:00:00","EventArgs":{"BatchId":"7"}}""";

        public void Has(string eventName, params long[] ids)
        {
            if (!_events.TryGetValue(eventName, out var list)) _events[eventName] = list = [];
            list.AddRange(ids.Where(id => !list.Contains(id)));
        }

        /// <summary>Lo que pasa en el Sizer mientras STR se suscribe a un evento.</summary>
        public Action<string>? OnSubscribe { get; set; }

        public Task<bool> SubscribeAsync(string eventName, string callbackUri, CancellationToken ct)
        {
            OnSubscribe?.Invoke(eventName);
            return Task.FromResult(true);
        }

        public Task<bool> UnsubscribeAsync(string eventName, string callbackUri, CancellationToken ct) => Task.FromResult(true);

        public Task<long> GetLastEventIdAsync(string eventName, CancellationToken ct) => Task.FromResult(_events[eventName][^1]);

        public int GetEventsCalls { get; private set; }

        /// <summary>La llamada a GetEvents con este número (contando desde 1) falla como un Sizer que no responde.</summary>
        public int? FailAtGetEventsCall { get; set; }

        public Task<string> GetEventsJsonAsync(string eventName, long from, long to, CancellationToken ct)
        {
            if (++GetEventsCalls == FailAtGetEventsCall) throw new HttpRequestException("El Sizer no respondió.");
            return Task.FromResult("[" + string.Join(",", _events[eventName].Where(id => id >= from && id <= to).Select(id => Json(eventName, id))) + "]");
        }
    }
}
