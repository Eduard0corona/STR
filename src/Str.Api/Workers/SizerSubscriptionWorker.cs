using Microsoft.Extensions.Options;
using Str.Application.Abstractions;
using Str.Integrations.Sizer;

namespace Str.Api.Workers;

/// <summary>
/// Mantiene a STR suscrito a los eventos del Sizer y recupera los que se hayan perdido
/// mientras STR estuvo apagado. El inbox descarta lo repetido, así que traer de más no duplica.
/// </summary>
public sealed class SizerSubscriptionWorker(
    IServiceScopeFactory scopes,
    IOptions<SizerOptions> options,
    ILogger<SizerSubscriptionWorker> log) : BackgroundService
{
    private readonly SizerOptions _options = options.Value;

    private bool Enabled => _options.SubscribeOnStartup && !string.IsNullOrWhiteSpace(_options.CallbackUrl);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled)
        {
            log.LogInformation("Suscripción al Sizer desactivada (Sizer:SubscribeOnStartup o Sizer:CallbackUrl).");
            return;
        }

        var wait = TimeSpan.FromMinutes(Math.Max(1, _options.ResubscribeMinutes));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await SyncAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "No se pudo sincronizar con el Sizer; se reintenta en {Wait}", wait);
            }

            try { await Task.Delay(wait, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task SyncAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<ISizerEventGateway>();
        var ingestor = scope.ServiceProvider.GetRequiredService<SizerEventIngestor>();
        var inbox = scope.ServiceProvider.GetRequiredService<IInbox>();

        foreach (var name in _options.Events.Distinct())
        {
            // Primero suscribir y luego recuperar: así no queda hueco entre ambos pasos.
            var subscribed = await gateway.SubscribeAsync(name, _options.CallbackUrl, ct);
            if (!subscribed) log.LogWarning("El Sizer rechazó la suscripción a {Event}", name);

            var cursor = await inbox.GetLastSequenceAsync(SizerEventIngestor.Source, name, ct);
            if (cursor is null) continue; // Primera vez: no hay punto de partida que recuperar.

            var last = await gateway.GetLastEventIdAsync(name, ct);
            if (last == cursor) continue;

            // Si el Sizer va por detrás de nuestro cursor, reinició su numeración: se pide desde el inicio.
            var from = last < cursor ? 0 : cursor.Value;
            var json = await gateway.GetEventsJsonAsync(name, from, last, ct);
            var added = await ingestor.IngestAsync(json, ct);
            if (added > 0) log.LogInformation("Recuperados {Count} eventos {Event} del Sizer", added, name);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (!Enabled) return;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var scope = scopes.CreateAsyncScope();
            var gateway = scope.ServiceProvider.GetRequiredService<ISizerEventGateway>();
            foreach (var name in _options.Events.Distinct())
                await gateway.UnsubscribeAsync(name, _options.CallbackUrl, timeout.Token);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "No se pudo cancelar la suscripción al Sizer al apagar");
        }
    }
}
