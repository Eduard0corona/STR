using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Str.Application.Abstractions;
using Str.Domain.Traceability;
using Str.Infrastructure;
using Str.Integrations.Plc;

namespace Str.Tests;

/// <summary>Lo que llega al dashboard: los avisos que salieron con FlushAsync, en orden.</summary>
public sealed class NotificationProbe
{
    public ConcurrentQueue<string> Flushed { get; } = new();

    public int FlushCalls;

    /// <summary>Corre al inicio de cada FlushAsync; sirve para mirar la base en ese momento o para fallar.</summary>
    public Func<Task>? OnFlush { get; set; }
}

/// <summary>Igual que SignalRNotifier: uno por operación, acumula y entrega en FlushAsync.</summary>
public sealed class ProbeNotifier(NotificationProbe probe) : IRealtimeNotifier
{
    private readonly List<string> _pending = [];

    public void Queue(string eventName, object payload) => _pending.Add(eventName);

    public async Task FlushAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref probe.FlushCalls);
        if (probe.OnFlush is { } onFlush) await onFlush();
        foreach (var name in _pending) probe.Flushed.Enqueue(name);
        _pending.Clear();
    }
}

/// <summary>Los mismos puertos que recibe TraceabilityService a través de los handlers reales.</summary>
public sealed record InboxHandlerPorts(IStrDbContext Db, IOutbox Outbox, IRealtimeNotifier Notifier);

/// <summary>Qué hace el handler de prueba con cada mensaje del inbox y con qué mensajes lo llamaron.</summary>
public sealed class InboxScript
{
    public const string OutboxDestination = "log";

    public ConcurrentQueue<long> Calls { get; } = new();

    /// <summary>
    /// Corre dentro de la transacción del mensaje. Por omisión hace lo mismo que una regla de trazabilidad: registra un
    /// lote con la clave del mensaje como código y encola un envío, por los puertos y sin guardar. Los dos cambios solo
    /// deben quedar si el mensaje se confirma.
    /// </summary>
    public Func<InboxItem, InboxHandlerPorts, Task> Handle { get; set; } = (item, ports) =>
    {
        ports.Db.Lots.Add(new Lot(item.MessageKey, DateTimeOffset.UtcNow));
        ports.Outbox.Enqueue(OutboxDestination, $"lote:{item.MessageKey}", "Prueba", "{}");
        ports.Notifier.Queue("changed", new { kind = "lot" });
        return Task.CompletedTask;
    };
}

public sealed class ScriptedInboxHandler(InboxScript script, IStrDbContext db, IOutbox outbox, IRealtimeNotifier notifier)
    : IInboxHandler
{
    public const string SourceName = "prueba";

    public string Source => SourceName;

    public Task HandleAsync(InboxItem item, CancellationToken ct)
    {
        script.Calls.Enqueue(item.Id);
        return script.Handle(item, new InboxHandlerPorts(db, outbox, notifier));
    }
}

/// <summary>Qué hace el adaptador de ERP de prueba con cada envío y qué envíos recibió.</summary>
public sealed class OutboxScript
{
    public ConcurrentQueue<OutboxItem> Calls { get; } = new();

    public Func<OutboxItem, Task> Publish { get; set; } = _ => Task.CompletedTask;
}

public sealed class ScriptedErpPublisher(OutboxScript script) : IErpPublisher
{
    public const string DestinationName = "erp-prueba";

    public string Destination => DestinationName;

    public Task PublishAsync(OutboxItem item, CancellationToken ct)
    {
        script.Calls.Enqueue(item);
        return script.Publish(item);
    }
}

public static class MessagingServices
{
    /// <summary>
    /// La infraestructura de la API (AddInfrastructure) con el handler, el ERP y el notificador de prueba. Así los
    /// puertos que usa el handler resuelven al mismo StrDbContext que abre la transacción del worker, como en planta.
    /// Los workers registrados como hosted services no arrancan: aquí no hay host que los inicie.
    /// </summary>
    public static ServiceProvider Build(
        PostgresFixture pg, NotificationProbe probe, InboxScript? inbox = null, OutboxScript? outbox = null)
    {
        var services = new ServiceCollection();
        services.AddInfrastructure(pg.ConnectionString);
        services.AddSingleton(probe);
        services.AddScoped<IRealtimeNotifier, ProbeNotifier>();
        services.AddSingleton(inbox ?? new InboxScript());
        services.AddScoped<IInboxHandler, ScriptedInboxHandler>();
        services.AddSingleton(outbox ?? new OutboxScript());
        services.AddScoped<IErpPublisher, ScriptedErpPublisher>();
        return services.BuildServiceProvider();
    }
}

/// <summary>Los requests rechazados en memoria, para las pruebas que no tienen base o cuya base no responde a propósito.</summary>
public sealed class InMemoryRejectedRequestLog : IRejectedRequestLog
{
    private readonly Lock _lock = new();
    private readonly List<RejectedRequest> _items = [];

    public Task RecordAsync(RejectedRequest request, CancellationToken ct)
    {
        lock (_lock) _items.Add(request);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RejectedRequest>> RecentAsync(string source, int limit, CancellationToken ct)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<RejectedRequest>>(
                _items.Where(r => r.Source == source).Reverse().Take(limit).ToList());
    }

    public static PlcRejections Plc(TimeProvider time) => new(new InMemoryRejectedRequestLog(), time);
}
