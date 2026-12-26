using Microsoft.Extensions.Options;
using Str.Api.Status;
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
    SizerConnectionStatus status,
    ILogger<SizerSubscriptionWorker> log) : BackgroundService
{
    private readonly SizerOptions _options = options.Value;

    // La primera sincronización de la corrida recupera lo que pasó con STR abajo: no dice nada del callback.
    private bool _synced;

    private bool Enabled => _options.SubscribeOnStartup && !string.IsNullOrWhiteSpace(_options.CallbackUrl);

    /// <summary>
    /// Tiempo para darse de baja de todos los eventos al apagar. Los UnSubscribe pasan por SizerCallGate, así que van
    /// separados por la pausa mínima; se suma un margen para la petición más lenta (el cliente corta a los 15 s).
    /// </summary>
    public static TimeSpan UnsubscribeBudget(SizerOptions options) =>
        TimeSpan.FromSeconds(options.MinSecondsBetweenCalls * options.Events.Distinct().Count() + 15);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled)
        {
            log.LogInformation("Suscripción al Sizer desactivada (Sizer:SubscribeOnStartup o Sizer:CallbackUrl).");
            return;
        }
        // Se suscribe igual: el aviso es para quien mira la consola, como en la vista Técnico.
        if (SizerCallbackAddress.IsLocalWhileSizerIsRemote(_options.BaseUrl, _options.CallbackUrl))
            log.LogWarning(
                "Sizer:CallbackUrl ({CallbackUrl}) apunta a esta misma máquina y Sizer:BaseUrl ({BaseUrl}) no: si el Sizer " +
                "está en otra máquina, se mandará los eventos a sí mismo. Pon la IP de STR que alcanza la PC del Sizer.",
                StatusConfig.SafeCallbackUrl(_options.CallbackUrl), StatusConfig.SafeUrl(_options.BaseUrl));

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

    /// <summary>
    /// Una sincronización: suscribe cada evento y recupera lo que falte. La primera de la corrida trae lo que pasó con
    /// STR abajo; las siguientes solo traen algo si el callback no lo entregó (SizerConnectionStatus.Recovered).
    /// Pública para las pruebas; en planta solo la llama ExecuteAsync.
    /// </summary>
    public async Task SyncAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<ISizerEventGateway>();
        var recovery = scope.ServiceProvider.GetRequiredService<SizerEventRecovery>();

        foreach (var name in _options.Events.Distinct())
        {
            // El punto de partida, solo la primera vez; luego suscribir y recuperar: así no queda hueco entre los pasos.
            // Cada llamada espera su turno en SizerCallGate, así que con 4 eventos una sincronización tarda de 40 a 60 s,
            // y la primera de una instalación nueva, unos 20 s más.
            await recovery.EnsureStartAsync(name, ct);
            var subscribed = await gateway.SubscribeAsync(name, _options.CallbackUrl, ct);
            status.Subscribed(name, subscribed);
            if (!subscribed) log.LogWarning("El Sizer rechazó la suscripción a {Event}", name);

            // Por tramo: si uno falla, lo que trajeron los anteriores ya entró, y la vista Técnico y el log lo dicen igual.
            var added = 0;
            try
            {
                await recovery.RecoverAsync(name, ct, batch =>
                {
                    added += batch;
                    status.Recovered(batch, initialSync: !_synced);
                });
            }
            finally
            {
                if (added > 0) log.LogInformation("Recuperados {Count} eventos {Event} del Sizer", added, name);
            }
        }
        _synced = true;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (!Enabled) return;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(UnsubscribeBudget(_options));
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
