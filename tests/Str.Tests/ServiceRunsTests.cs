using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Str.Infrastructure.Monitoring;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Queries;

namespace Str.Tests;

/// <summary>Los huecos entre corridas de STR: lo que el PLC mandó en ellos pudo no llegar (pregunta M4).</summary>
public sealed class ServiceRunGapsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private static ServiceRun Run(int startMin, int lastSeenMin, int? stoppedMin = null) => new()
    {
        Id = Guid.NewGuid(),
        StartedAt = T0.AddMinutes(startMin),
        LastSeenAt = T0.AddMinutes(lastSeenMin),
        StoppedAt = stoppedMin is { } s ? T0.AddMinutes(s) : null,
    };

    [Fact]
    public void A_clean_stop_leaves_an_exact_gap_until_the_next_start()
    {
        var gap = Assert.Single(ServiceRunGaps.Between([Run(0, 60, 60), Run(75, 90)]));

        Assert.Equal(new Downtime(T0.AddMinutes(60), T0.AddMinutes(75), Clean: true), gap);
    }

    [Fact]
    public void A_crash_leaves_a_gap_from_the_last_heartbeat_marked_as_not_clean()
    {
        var gap = Assert.Single(ServiceRunGaps.Between([Run(0, 42), Run(50, 55)]));

        Assert.Equal(new Downtime(T0.AddMinutes(42), T0.AddMinutes(50), Clean: false), gap);
    }

    [Fact]
    public void The_run_that_is_still_going_leaves_no_gap_after_it()
    {
        Assert.Empty(ServiceRunGaps.Between([Run(0, 120)]));
        Assert.Single(ServiceRunGaps.Between([Run(0, 10, 10), Run(20, 120)]));
    }

    [Fact]
    public void Overlapping_runs_leave_no_gap_and_the_one_that_ends_last_decides()
    {
        // Dos procesos a la vez: el segundo arrancó antes de que el primero terminara.
        var gaps = ServiceRunGaps.Between([Run(0, 100), Run(30, 40, 40), Run(110, 120)]);

        Assert.Equal(new Downtime(T0.AddMinutes(100), T0.AddMinutes(110), Clean: false), Assert.Single(gaps));
    }

    [Fact]
    public void Runs_in_any_order_give_the_gaps_oldest_first()
    {
        var gaps = ServiceRunGaps.Between([Run(200, 210), Run(0, 10, 10), Run(100, 150)]);

        Assert.Equal(new[] { T0.AddMinutes(10), T0.AddMinutes(150) }, gaps.Select(g => g.From));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class ServiceRunRecorderTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(T0);
    private ServiceProvider _services = null!;

    public Task InitializeAsync()
    {
        _services = new ServiceCollection()
            .AddDbContext<StrDbContext>(o => o.UseNpgsql(pg.ConnectionString))
            .BuildServiceProvider();
        return pg.ResetAsync();
    }

    public async Task DisposeAsync() => await _services.DisposeAsync();

    private ServiceRunRecorder Recorder(IHostApplicationLifetime? lifetime = null) =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), _time, NullLogger<ServiceRunRecorder>.Instance, lifetime);

    private sealed class Lifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _stopping = new();
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => _stopping.Cancel();
    }

    private async Task<List<ServiceRun>> Runs()
    {
        await using var db = pg.CreateContext();
        return await db.ServiceRuns.AsNoTracking().ToListAsync(Ct);
    }

    [Fact]
    public async Task The_first_heartbeat_creates_the_run_and_the_next_ones_only_move_its_last_seen_time()
    {
        var recorder = Recorder();
        _time.Advance(TimeSpan.FromSeconds(3));
        await recorder.RecordAliveAsync(Ct);
        _time.Advance(TimeSpan.FromMinutes(1));
        await recorder.RecordAliveAsync(Ct);

        var run = Assert.Single(await Runs());
        Assert.Equal(recorder.RunId, run.Id);
        Assert.Equal(T0, run.StartedAt);
        Assert.Equal(T0.AddSeconds(63), run.LastSeenAt);
        Assert.Null(run.StoppedAt);
    }

    [Fact]
    public async Task Stopping_marks_the_run_as_stopped_and_creates_it_if_the_database_never_answered_before()
    {
        var running = Recorder();
        await running.RecordAliveAsync(Ct);
        var neverRecorded = Recorder();
        _time.Advance(TimeSpan.FromMinutes(5));

        await running.RecordStopAsync(Ct);
        await neverRecorded.RecordStopAsync(Ct);

        var runs = await Runs();
        Assert.Equal(2, runs.Count);
        Assert.All(runs, r => Assert.Equal(T0.AddMinutes(5), r.StoppedAt));
        Assert.All(runs, r => Assert.Equal(T0, r.StartedAt));
    }

    [Fact]
    public async Task The_stop_counts_from_when_str_began_shutting_down_not_from_when_the_process_ended()
    {
        // Al apagarse, STR deja de recibir de inmediato, pero tarda en darse de baja del Sizer.
        var lifetime = new Lifetime();
        var recorder = Recorder(lifetime);
        await recorder.RecordAliveAsync(Ct);
        _time.Advance(TimeSpan.FromMinutes(2));
        lifetime.StopApplication();
        _time.Advance(TimeSpan.FromSeconds(25));

        await recorder.RecordStopAsync(Ct);

        var run = Assert.Single(await Runs());
        Assert.Equal(T0.AddMinutes(2), run.StoppedAt);
        Assert.Equal(T0.AddMinutes(2).AddSeconds(25), run.LastSeenAt);
    }

    [Fact]
    public async Task Starting_and_stopping_the_hosted_service_leaves_one_stopped_run()
    {
        var recorder = Recorder();

        await recorder.StartAsync(Ct);
        await recorder.StopAsync(Ct);

        var run = Assert.Single(await Runs());
        Assert.NotNull(run.StoppedAt);
    }
}

/// <summary>
/// Cómo se leen las corridas de la base para un periodo (la trazabilidad de un lote y la vista Técnico): solo las que
/// hacen falta para cerrar los huecos que cruzan sus extremos.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ServiceRunGapsQueryTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static ServiceRun Run(int startMin, int lastSeenMin, int? stoppedMin = null) => new()
    {
        Id = Guid.NewGuid(),
        StartedAt = T0.AddMinutes(startMin),
        LastSeenAt = T0.AddMinutes(lastSeenMin),
        StoppedAt = stoppedMin is { } s ? T0.AddMinutes(s) : null,
    };

    [Fact]
    public async Task With_overlapping_runs_before_the_period_the_one_that_ended_last_closes_the_gap()
    {
        // Dos procesos a la vez antes del periodo: A corrió hasta los 100 y se cayó; B arrancó después y se detuvo a
        // los 40. El hueco es de 100 a 110 y no fue limpio, aunque B sea la última que arrancó antes del periodo.
        await using (var db = pg.CreateContext())
        {
            db.ServiceRuns.AddRange(Run(0, 100), Run(30, 40, 40), Run(110, 120));
            await db.SaveChangesAsync(Ct);
        }

        await using var read = pg.CreateContext();
        var gaps = await ServiceRunGaps.OverlappingAsync(read, T0.AddMinutes(35), T0.AddMinutes(120), Ct);

        Assert.Equal(new Downtime(T0.AddMinutes(100), T0.AddMinutes(110), Clean: false), Assert.Single(gaps));
    }
}
