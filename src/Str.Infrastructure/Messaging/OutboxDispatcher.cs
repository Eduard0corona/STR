using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Str.Application.Abstractions;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Messaging;

/// <summary>
/// Entrega "al menos una vez": si el destino cae, el mensaje se queda en la tabla
/// y se reintenta con espera creciente. El destino debe deduplicar por IdempotencyKey.
/// </summary>
public sealed class OutboxDispatcher(IServiceScopeFactory scopes, ILogger<OutboxDispatcher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var worked = await DispatchOneAsync(ct);
                if (!worked) await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                log.LogError(ex, "Fallo en el ciclo del outbox");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    internal async Task<bool> DispatchOneAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StrDbContext>();
        var publishers = scope.ServiceProvider.GetServices<IErpPublisher>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var batch = await db.Outbox.FromSqlRaw(@"
            SELECT * FROM outbox_messages
            WHERE processed_at IS NULL AND next_attempt_at <= now()
            ORDER BY id
            LIMIT 1
            FOR UPDATE SKIP LOCKED").ToListAsync(ct);

        var msg = batch.FirstOrDefault();
        if (msg is null) return false;

        try
        {
            var publisher = publishers.FirstOrDefault(p => p.Destination == msg.Destination)
                ?? throw new InvalidOperationException($"Sin adaptador para el destino '{msg.Destination}'");

            await publisher.PublishAsync(
                new OutboxItem(msg.Id, msg.Destination, msg.IdempotencyKey, msg.MessageType, msg.Payload, msg.CreatedAt), ct);

            msg.ProcessedAt = DateTimeOffset.UtcNow;
        }
        // Solo el apagado del worker se deja pasar sin contar un intento. El timeout de un HttpClient también es
        // OperationCanceledException, pero es una falla del envío y tiene que contar.
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            msg.Attempts++;
            msg.LastError = ex.Message;
            // 5 s, 10 s, 20 s... con tope de 10 minutos.
            var seconds = Math.Min(600, 5 * Math.Pow(2, Math.Min(msg.Attempts - 1, 10)));
            msg.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(seconds);
            log.LogWarning(ex, "Envío {Id} a {Destination} falló (intento {Attempts})", msg.Id, msg.Destination, msg.Attempts);
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        try
        {
            var notifier = scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();
            notifier.Queue("changed", new { kind = "outbox" });
            await notifier.FlushAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "No se pudo avisar al dashboard");
        }
        return true;
    }
}
