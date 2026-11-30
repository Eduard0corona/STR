using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Str.Domain.Traceability;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// Un ciclo de InboxProcessor a la vez (ProcessOneAsync) contra PostgreSQL real, con la misma composición de servicios
/// que la API. Lo que importa: un mensaje y sus cambios se confirman juntos, las fallas cuentan intentos, dos workers
/// nunca toman el mismo mensaje y los avisos salen solo después del commit.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class InboxProcessorTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    // Tope para las esperas: si SKIP LOCKED no funcionara, un worker se quedaría bloqueado en vez de fallar.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(15);

    private readonly InboxScript _script = new();
    private readonly NotificationProbe _probe = new();
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _services = MessagingServices.Build(pg, _probe, inbox: _script);
    }

    public async Task DisposeAsync() => await _services.DisposeAsync();

    private InboxProcessor NewWorker() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<InboxProcessor>.Instance);

    private Task<bool> ProcessOne(CancellationToken? ct = null) => NewWorker().ProcessOneAsync(ct ?? Ct).WaitAsync(Guard);

    private async Task<long> Add(string key, string source = ScriptedInboxHandler.SourceName)
    {
        await using var db = pg.CreateContext();
        Assert.True(await new EfInbox(db).TryAddAsync(source, key, "Prueba", "{}", null, Ct));
        return await db.Inbox.Where(m => m.Source == source && m.MessageKey == key).Select(m => m.Id).SingleAsync(Ct);
    }

    private async Task<InboxMessage> Message(long id)
    {
        await using var db = pg.CreateContext();
        return await db.Inbox.AsNoTracking().SingleAsync(m => m.Id == id, Ct);
    }

    private async Task<string[]> LotCodes()
    {
        await using var db = pg.CreateContext();
        return await db.Lots.OrderBy(l => l.Code).Select(l => l.Code).ToArrayAsync(Ct);
    }

    private async Task<string[]> OutboxKeys()
    {
        await using var db = pg.CreateContext();
        return await db.Outbox.OrderBy(m => m.IdempotencyKey).Select(m => m.IdempotencyKey).ToArrayAsync(Ct);
    }

    private async Task SetAttempts(long id, int attempts)
    {
        await using var db = pg.CreateContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE inbox_messages SET attempts = {attempts} WHERE id = {id}", Ct);
    }

    // ---------- Procesar ----------

    [Fact]
    public async Task Message_and_its_changes_are_committed_together_and_processed_once()
    {
        var id = await Add("L-1");

        Assert.True(await ProcessOne());

        var message = await Message(id);
        Assert.NotNull(message.ProcessedAt);
        Assert.Equal(0, message.Attempts);
        Assert.Null(message.LastError);
        Assert.Equal(new[] { "L-1" }, await LotCodes());
        Assert.Equal(new[] { "lote:L-1" }, await OutboxKeys());

        Assert.False(await ProcessOne());
        Assert.Equal(new[] { id }, _script.Calls);
    }

    [Fact]
    public async Task Messages_are_taken_in_arrival_order()
    {
        var ids = new[] { await Add("L-1"), await Add("L-2"), await Add("L-3") };

        for (var i = 0; i < ids.Length; i++) Assert.True(await ProcessOne());

        Assert.Equal(ids, _script.Calls);
    }

    // ---------- Fallas y reintentos ----------

    [Fact]
    public async Task Failed_handler_rolls_back_its_changes_counts_the_attempt_and_sends_no_notification()
    {
        var id = await Add("L-1");
        _script.Handle = async (item, ports) =>
        {
            // Aun guardado dentro de la transacción, el cambio debe deshacerse.
            ports.Db.Lots.Add(new Lot("PARCIAL", DateTimeOffset.UtcNow));
            ports.Outbox.Enqueue(InboxScript.OutboxDestination, "lote:PARCIAL", "Prueba", "{}");
            await ports.Db.SaveChangesAsync();
            ports.Notifier.Queue("changed", new { kind = "lot" });
            throw new InvalidOperationException("falla de prueba");
        };

        Assert.True(await ProcessOne());

        var message = await Message(id);
        Assert.Null(message.ProcessedAt);
        Assert.Equal(1, message.Attempts);
        Assert.Equal("falla de prueba", message.LastError);
        Assert.Empty(await LotCodes());
        Assert.Empty(await OutboxKeys());
        Assert.Equal(0, _probe.FlushCalls);
        Assert.Empty(_probe.Flushed);
    }

    [Fact]
    public async Task Failed_message_is_retried_and_applied_once_when_the_handler_recovers()
    {
        var id = await Add("L-1");
        var calls = 0;
        var normal = _script.Handle;
        _script.Handle = (item, ports) =>
            ++calls == 1 ? throw new InvalidOperationException("falla de prueba") : normal(item, ports);

        Assert.True(await ProcessOne());
        Assert.True(await ProcessOne());

        var message = await Message(id);
        Assert.NotNull(message.ProcessedAt);
        Assert.Equal(1, message.Attempts);
        Assert.Equal(new[] { id, id }, _script.Calls);
        Assert.Equal(new[] { "L-1" }, await LotCodes());
        Assert.Equal(new[] { "lote:L-1" }, await OutboxKeys());
    }

    [Fact]
    public async Task Message_that_uses_its_last_attempt_is_left_aside_and_the_next_one_goes_on()
    {
        var failing = await Add("FALLA");
        var next = await Add("L-2");
        await SetAttempts(failing, InboxProcessor.MaxAttempts - 1);
        var normal = _script.Handle;
        _script.Handle = (item, ports) =>
            item.Id == failing ? throw new InvalidOperationException("falla de prueba") : normal(item, ports);

        Assert.True(await ProcessOne());
        Assert.True(await ProcessOne());
        Assert.False(await ProcessOne());

        Assert.Equal(new[] { failing, next }, _script.Calls);
        var left = await Message(failing);
        Assert.Null(left.ProcessedAt);
        Assert.Equal(InboxProcessor.MaxAttempts, left.Attempts);
        Assert.NotNull((await Message(next)).ProcessedAt);
    }

    [Fact]
    public async Task Message_from_a_source_without_handler_counts_as_failed()
    {
        var id = await Add("k", source: "desconocido");

        Assert.True(await ProcessOne());

        var message = await Message(id);
        Assert.Null(message.ProcessedAt);
        Assert.Equal(1, message.Attempts);
        Assert.Contains("desconocido", message.LastError);
        Assert.Empty(_script.Calls);
    }

    [Fact]
    public async Task Timeout_inside_the_handler_counts_as_a_failed_attempt()
    {
        // HttpClient informa su timeout con TaskCanceledException aunque nadie haya cancelado el worker,
        // por ejemplo una llamada al Sizer al activar un lote.
        var id = await Add("L-1");
        _script.Handle = (_, _) => throw new TaskCanceledException("Timeout del Sizer");

        Assert.True(await ProcessOne());

        var message = await Message(id);
        Assert.Null(message.ProcessedAt);
        Assert.Equal(1, message.Attempts);
        Assert.Equal("Timeout del Sizer", message.LastError);
    }

    [Fact]
    public async Task Shutdown_during_the_handler_rolls_back_and_does_not_count_an_attempt()
    {
        var id = await Add("L-1");
        using var shutdown = new CancellationTokenSource();
        _script.Handle = async (_, ports) =>
        {
            ports.Db.Lots.Add(new Lot("PARCIAL", DateTimeOffset.UtcNow));
            await ports.Db.SaveChangesAsync();
            await shutdown.CancelAsync();
            shutdown.Token.ThrowIfCancellationRequested();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessOne(shutdown.Token));

        var message = await Message(id);
        Assert.Null(message.ProcessedAt);
        Assert.Equal(0, message.Attempts);
        Assert.Empty(await LotCodes());
    }

    // ---------- Concurrencia (SKIP LOCKED) ----------

    [Fact]
    public async Task Message_locked_by_another_worker_is_skipped_without_waiting()
    {
        var locked = await Add("L-1");
        var free = await Add("L-2");
        await using var other = pg.CreateContext();
        await using (var tx = await other.Database.BeginTransactionAsync(Ct))
        {
            await other.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM inbox_messages WHERE id = {locked} FOR UPDATE", Ct);

            Assert.True(await ProcessOne());
            Assert.False(await ProcessOne());
            Assert.Equal(new[] { free }, _script.Calls);

            await tx.RollbackAsync(Ct);
        }

        Assert.True(await ProcessOne());
        Assert.Equal(new[] { free, locked }, _script.Calls);
    }

    [Fact]
    public async Task Two_workers_at_the_same_time_take_different_messages()
    {
        var ids = new[] { await Add("L-1"), await Add("L-2") };
        var bothInside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inside = 0;
        var normal = _script.Handle;
        _script.Handle = async (item, ports) =>
        {
            // Cada worker espera aquí, con su mensaje bloqueado en su transacción, hasta que el otro también entra.
            // Si ambos tomaran el mismo mensaje, o uno esperara el bloqueo del otro, nunca coincidirían.
            if (Interlocked.Increment(ref inside) == 2) bothInside.TrySetResult();
            await bothInside.Task.WaitAsync(Guard);
            await normal(item, ports);
        };

        var worked = await Task.WhenAll(NewWorker().ProcessOneAsync(Ct), NewWorker().ProcessOneAsync(Ct)).WaitAsync(Guard * 2);

        Assert.True(bothInside.Task.IsCompletedSuccessfully, "Los dos workers no llegaron a procesar al mismo tiempo.");
        Assert.All(worked, Assert.True);
        Assert.Equal(ids, _script.Calls.Order());
        Assert.Equal(new[] { "L-1", "L-2" }, await LotCodes());
        foreach (var id in ids)
        {
            var message = await Message(id);
            Assert.NotNull(message.ProcessedAt);
            Assert.Equal(0, message.Attempts);
        }
    }

    // ---------- Avisos al dashboard ----------

    [Fact]
    public async Task Notifications_go_out_only_after_the_commit()
    {
        var id = await Add("L-1");
        bool? committedWhenFlushed = null;
        _probe.OnFlush = async () =>
        {
            // Otra conexión solo ve lo confirmado. Cada FlushAsync cuenta: uno solo antes del commit hace fallar.
            await using var db = pg.CreateContext();
            var committed = await db.Inbox.AnyAsync(m => m.Id == id && m.ProcessedAt != null)
                && await db.Lots.AnyAsync(l => l.Code == "L-1")
                && await db.Outbox.AnyAsync(m => m.IdempotencyKey == "lote:L-1");
            committedWhenFlushed = (committedWhenFlushed ?? true) && committed;
        };

        Assert.True(await ProcessOne());

        Assert.True(committedWhenFlushed);
        Assert.Equal(new[] { "changed" }, _probe.Flushed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_notification_does_not_undo_the_processed_message(bool timeout)
    {
        var id = await Add("L-1");
        _probe.OnFlush = () => throw (timeout
            ? (Exception)new TaskCanceledException("Timeout de SignalR")
            : new InvalidOperationException("SignalR caído"));

        Assert.True(await ProcessOne());

        var message = await Message(id);
        Assert.NotNull(message.ProcessedAt);
        Assert.Equal(0, message.Attempts);
        Assert.Equal(new[] { "L-1" }, await LotCodes());
        Assert.False(await ProcessOne());
    }
}
