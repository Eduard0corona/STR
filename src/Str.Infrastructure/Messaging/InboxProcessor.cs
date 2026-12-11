using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Str.Application.Abstractions;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Messaging;

/// <summary>
/// Toma un mensaje pendiente a la vez. El handler y el marcado como procesado
/// van en la misma transacción: o se aplica todo o nada.
/// </summary>
public sealed class InboxProcessor(
    IServiceScopeFactory scopes, ILogger<InboxProcessor> log, InboxSignal? signal = null) : BackgroundService
{
    internal const int MaxAttempts = 10;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var worked = await ProcessOneAsync(ct);
                if (!worked)
                {
                    if (signal is null) await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    else await signal.WaitAsync(TimeSpan.FromSeconds(1), ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                log.LogError(ex, "Fallo en el ciclo del inbox");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    internal async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StrDbContext>();
        var handlers = scope.ServiceProvider.GetServices<IInboxHandler>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // SKIP LOCKED: dos instancias nunca toman el mismo mensaje.
        var batch = await db.Inbox.FromSqlInterpolated($@"
            SELECT * FROM inbox_messages
            WHERE processed_at IS NULL AND attempts < {MaxAttempts}
            ORDER BY id
            LIMIT 1
            FOR UPDATE SKIP LOCKED").ToListAsync(ct);

        var msg = batch.FirstOrDefault();
        if (msg is null) return false;

        var id = msg.Id;
        try
        {
            var handler = handlers.FirstOrDefault(h => h.Source == msg.Source)
                ?? throw new InvalidOperationException($"Sin handler para el origen '{msg.Source}'");

            await handler.HandleAsync(
                new InboxItem(msg.Id, msg.Source, msg.MessageKey, msg.EventType, msg.Payload, msg.ReceivedAt), ct);

            msg.ProcessedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await FlushNotificationsAsync(scope.ServiceProvider, ct);
        }
        // Solo el apagado del worker se deja pasar sin contar un intento. El timeout de un HttpClient también es
        // OperationCanceledException, pero es una falla del mensaje y tiene que contar.
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Mensaje de inbox {Id} falló", id);
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var error = ex.Message;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE inbox_messages SET attempts = attempts + 1, last_error = {error} WHERE id = {id}", ct);
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
        return true;
    }

    // Los avisos al dashboard salen solo después de confirmar; si fallan, el mensaje ya quedó procesado.
    private async Task FlushNotificationsAsync(IServiceProvider services, CancellationToken ct)
    {
        try
        {
            await services.GetRequiredService<IRealtimeNotifier>().FlushAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "No se pudo avisar al dashboard");
        }
    }
}
