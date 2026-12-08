using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Monitoring;

public static class AppVersion
{
    /// <summary>Versión con el commit del que se compiló (lo agrega el SDK de .NET al compilar en el repositorio).</summary>
    public static string Current { get; } =
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "desconocida";
}

/// <summary>
/// Registra cada corrida de STR en service_runs: al arrancar, un latido cada minuto y la hora en que se detiene. Entre
/// una corrida y la siguiente queda el hueco en que STR no estuvo corriendo (<see cref="Queries.ServiceRunGaps"/>).
/// Si la base no responde, lo intenta en el siguiente latido: registrar la corrida nunca detiene a la API.
/// </summary>
public sealed class ServiceRunRecorder : BackgroundService
{
    public static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<ServiceRunRecorder> _log;
    private DateTimeOffset? _stoppingAt;

    public ServiceRunRecorder(
        IServiceScopeFactory scopes, TimeProvider time, ILogger<ServiceRunRecorder> log,
        IHostApplicationLifetime? lifetime = null)
    {
        _scopes = scopes;
        _time = time;
        _log = log;
        StartedAt = time.GetUtcNow();
        // STR deja de recibir eventos en cuanto empieza a apagarse, aunque el proceso tarde más en terminar (se da de
        // baja del Sizer con una pausa entre llamadas). La parada cuenta desde ahí: si se arranca otra corrida antes de
        // que esta termine, el hueco entre las dos sigue viéndose.
        lifetime?.ApplicationStopping.Register(() => _stoppingAt ??= _time.GetUtcNow());
    }

    public Guid RunId { get; } = Guid.NewGuid();
    public DateTimeOffset StartedAt { get; }
    public string Version { get; } = AppVersion.Current;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RecordAliveAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "No se pudo registrar la corrida de STR; se reintenta en {Wait}", Heartbeat);
            }

            try { await Task.Delay(Heartbeat, _time, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        try
        {
            await RecordStopAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "No se pudo registrar que STR se detuvo; esta corrida se verá como caída");
        }
    }

    /// <summary>La primera vez crea la corrida; después solo mueve la hora del último latido.</summary>
    public async Task RecordAliveAsync(CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StrDbContext>();
        var now = _time.GetUtcNow();
        var updated = await db.ServiceRuns
            .Where(r => r.Id == RunId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LastSeenAt, now), ct);
        if (updated > 0) return;

        db.ServiceRuns.Add(new ServiceRun { Id = RunId, StartedAt = StartedAt, LastSeenAt = now, Version = Version });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Marca la corrida como detenida, con la hora en que STR empezó a apagarse. Si la base no respondió en toda la
    /// corrida, la crea ya detenida.
    /// </summary>
    public async Task RecordStopAsync(CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StrDbContext>();
        var now = _time.GetUtcNow();
        var stoppedAt = _stoppingAt ?? now;
        var updated = await db.ServiceRuns
            .Where(r => r.Id == RunId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LastSeenAt, now).SetProperty(r => r.StoppedAt, stoppedAt), ct);
        if (updated > 0) return;

        db.ServiceRuns.Add(new ServiceRun
        {
            Id = RunId, StartedAt = StartedAt, LastSeenAt = now, StoppedAt = stoppedAt, Version = Version,
        });
        await db.SaveChangesAsync(ct);
    }
}
