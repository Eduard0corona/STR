using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// Un ciclo de OutboxDispatcher a la vez (DispatchOneAsync) contra PostgreSQL real. Lo que importa: cada envío llega
/// al ERP con su clave, una falla se reintenta con espera creciente y sin rendirse, dos workers nunca envían el mismo
/// mensaje a la vez y el aviso al dashboard sale después del commit.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class OutboxDispatcherTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(15);

    // PostgreSQL guarda microsegundos y DateTimeOffset décimas de microsegundo.
    private static readonly TimeSpan Rounding = TimeSpan.FromMilliseconds(1);

    private readonly OutboxScript _script = new();
    private readonly NotificationProbe _probe = new();
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _services = MessagingServices.Build(pg, _probe, outbox: _script);
    }

    public async Task DisposeAsync() => await _services.DisposeAsync();

    private OutboxDispatcher NewWorker() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<OutboxDispatcher>.Instance);

    private Task<bool> DispatchOne(CancellationToken? ct = null) => NewWorker().DispatchOneAsync(ct ?? Ct).WaitAsync(Guard);

    private async Task<long> Enqueue(string key, string destination = ScriptedErpPublisher.DestinationName)
    {
        await using var db = pg.CreateContext();
        new EfOutbox(db).Enqueue(destination, key, "OutboundBinCompleted", $$"""{"binCode":"{{key}}"}""");
        await db.SaveChangesAsync(Ct);
        return await db.Outbox.Where(m => m.IdempotencyKey == key).Select(m => m.Id).SingleAsync(Ct);
    }

    private async Task<OutboxMessage> Message(long id)
    {
        await using var db = pg.CreateContext();
        return await db.Outbox.AsNoTracking().SingleAsync(m => m.Id == id, Ct);
    }

    private async Task MakeDue(long id)
    {
        await using var db = pg.CreateContext();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE outbox_messages SET next_attempt_at = now() - interval '1 second' WHERE id = {id}", Ct);
    }

    private async Task SetAttempts(long id, int attempts)
    {
        await using var db = pg.CreateContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE outbox_messages SET attempts = {attempts} WHERE id = {id}", Ct);
    }

    /// <summary>Hace fallar el envío y comprueba que el siguiente intento quede a la espera indicada.</summary>
    private async Task FailAndExpectWait(long id, int expectedAttempts, double expectedSeconds)
    {
        var before = DateTimeOffset.UtcNow;
        Assert.True(await DispatchOne());
        var after = DateTimeOffset.UtcNow;

        var message = await Message(id);
        Assert.Null(message.ProcessedAt);
        Assert.Equal(expectedAttempts, message.Attempts);
        var wait = TimeSpan.FromSeconds(expectedSeconds);
        Assert.InRange(message.NextAttemptAt, before + wait - Rounding, after + wait + Rounding);
    }

    // ---------- Entregar ----------

    [Fact]
    public async Task Due_message_is_delivered_once_with_its_key_and_marked_processed()
    {
        var id = await Enqueue("outbound-bin:1");

        Assert.True(await DispatchOne());

        var sent = Assert.Single(_script.Calls);
        Assert.Equal(id, sent.Id);
        Assert.Equal("outbound-bin:1", sent.IdempotencyKey);
        Assert.Equal("OutboundBinCompleted", sent.MessageType);
        Assert.Contains("outbound-bin:1", sent.Payload);
        var message = await Message(id);
        Assert.NotNull(message.ProcessedAt);
        Assert.Equal(0, message.Attempts);

        Assert.False(await DispatchOne());
        Assert.Single(_script.Calls);
    }

    [Fact]
    public async Task Messages_are_delivered_in_order()
    {
        var ids = new[] { await Enqueue("a"), await Enqueue("b"), await Enqueue("c") };

        for (var i = 0; i < ids.Length; i++) Assert.True(await DispatchOne());

        Assert.Equal(ids, _script.Calls.Select(c => c.Id));
    }

    // ---------- Fallas y reintentos ----------

    [Fact]
    public async Task Failed_delivery_keeps_the_error_and_waits_before_the_next_attempt()
    {
        var id = await Enqueue("outbound-bin:1");
        _script.Publish = _ => throw new HttpRequestException("ERP caído");

        await FailAndExpectWait(id, expectedAttempts: 1, expectedSeconds: 5);

        Assert.Equal("ERP caído", (await Message(id)).LastError);
        Assert.False(await DispatchOne());
        Assert.Single(_script.Calls);
    }

    [Fact]
    public async Task Wait_doubles_with_each_failure_up_to_ten_minutes()
    {
        var id = await Enqueue("outbound-bin:1");
        _script.Publish = _ => throw new HttpRequestException("ERP caído");

        await FailAndExpectWait(id, 1, 5);
        await MakeDue(id);
        await FailAndExpectWait(id, 2, 10);
        await MakeDue(id);
        await FailAndExpectWait(id, 3, 20);

        await SetAttempts(id, 20);
        await MakeDue(id);
        await FailAndExpectWait(id, 21, 600);
    }

    [Fact]
    public async Task Delivery_after_failures_repeats_the_same_key_and_ends_processed()
    {
        var id = await Enqueue("outbound-bin:1");
        var calls = 0;
        _script.Publish = _ => ++calls <= 2 ? throw new HttpRequestException("ERP caído") : Task.CompletedTask;

        for (var i = 0; i < 3; i++)
        {
            Assert.True(await DispatchOne());
            await MakeDue(id);
        }

        Assert.Equal(3, _script.Calls.Count);
        Assert.All(_script.Calls, c => Assert.Equal("outbound-bin:1", c.IdempotencyKey));
        var message = await Message(id);
        Assert.NotNull(message.ProcessedAt);
        Assert.Equal(2, message.Attempts);
        Assert.False(await DispatchOne());
    }

    [Fact]
    public async Task Message_for_a_destination_without_adapter_is_retried_later()
    {
        var id = await Enqueue("outbound-bin:1", destination: "sap");

        await FailAndExpectWait(id, 1, 5);

        Assert.Contains("sap", (await Message(id)).LastError);
        Assert.Empty(_script.Calls);
    }

    [Fact]
    public async Task Timeout_from_the_erp_counts_as_a_failed_attempt()
    {
        // HttpClient informa su timeout con TaskCanceledException aunque nadie haya cancelado el worker.
        var id = await Enqueue("outbound-bin:1");
        _script.Publish = _ => throw new TaskCanceledException("Timeout del ERP");

        await FailAndExpectWait(id, 1, 5);

        Assert.Equal("Timeout del ERP", (await Message(id)).LastError);
    }

    [Fact]
    public async Task Shutdown_during_delivery_leaves_the_message_due_without_counting_an_attempt()
    {
        var id = await Enqueue("outbound-bin:1");
        using var shutdown = new CancellationTokenSource();
        _script.Publish = async _ =>
        {
            await shutdown.CancelAsync();
            shutdown.Token.ThrowIfCancellationRequested();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DispatchOne(shutdown.Token));

        var message = await Message(id);
        Assert.Null(message.ProcessedAt);
        Assert.Equal(0, message.Attempts);
        Assert.True(message.NextAttemptAt <= DateTimeOffset.UtcNow);
    }

    // ---------- Concurrencia (SKIP LOCKED) ----------

    [Fact]
    public async Task Message_locked_by_another_worker_is_skipped_without_waiting()
    {
        var locked = await Enqueue("a");
        var free = await Enqueue("b");
        await using var other = pg.CreateContext();
        await using (var tx = await other.Database.BeginTransactionAsync(Ct))
        {
            await other.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM outbox_messages WHERE id = {locked} FOR UPDATE", Ct);

            Assert.True(await DispatchOne());
            Assert.False(await DispatchOne());
            Assert.Equal(new[] { free }, _script.Calls.Select(c => c.Id));

            await tx.RollbackAsync(Ct);
        }

        Assert.True(await DispatchOne());
        Assert.Equal(new[] { free, locked }, _script.Calls.Select(c => c.Id));
    }

    [Fact]
    public async Task Two_workers_at_the_same_time_deliver_different_messages()
    {
        var ids = new[] { await Enqueue("a"), await Enqueue("b") };
        var bothInside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inside = 0;
        _script.Publish = async _ =>
        {
            // Cada worker espera aquí con su mensaje bloqueado hasta que el otro también entra.
            if (Interlocked.Increment(ref inside) == 2) bothInside.TrySetResult();
            await bothInside.Task.WaitAsync(Guard);
        };

        var worked = await Task.WhenAll(NewWorker().DispatchOneAsync(Ct), NewWorker().DispatchOneAsync(Ct)).WaitAsync(Guard * 2);

        Assert.True(bothInside.Task.IsCompletedSuccessfully, "Los dos workers no llegaron a enviar al mismo tiempo.");
        Assert.All(worked, Assert.True);
        Assert.Equal(ids, _script.Calls.Select(c => c.Id).Order());
        foreach (var id in ids)
        {
            var message = await Message(id);
            Assert.NotNull(message.ProcessedAt);
            Assert.Equal(0, message.Attempts);
        }
    }

    // ---------- Avisos al dashboard ----------

    [Fact]
    public async Task Notification_goes_out_only_after_the_commit()
    {
        var id = await Enqueue("outbound-bin:1");
        bool? committedWhenFlushed = null;
        _probe.OnFlush = async () =>
        {
            // Otra conexión solo ve lo confirmado. Cada FlushAsync cuenta: uno solo antes del commit hace fallar.
            await using var db = pg.CreateContext();
            var committed = await db.Outbox.AnyAsync(m => m.Id == id && m.ProcessedAt != null);
            committedWhenFlushed = (committedWhenFlushed ?? true) && committed;
        };

        Assert.True(await DispatchOne());

        Assert.True(committedWhenFlushed);
        Assert.Equal(new[] { "changed" }, _probe.Flushed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_notification_does_not_undo_the_delivery(bool timeout)
    {
        var id = await Enqueue("outbound-bin:1");
        _probe.OnFlush = () => throw (timeout
            ? (Exception)new TaskCanceledException("Timeout de SignalR")
            : new InvalidOperationException("SignalR caído"));

        Assert.True(await DispatchOne());

        Assert.NotNull((await Message(id)).ProcessedAt);
        Assert.False(await DispatchOne());
        Assert.Single(_script.Calls);
    }
}
