using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Str.Application.Abstractions;
using Str.Domain.Traceability;
using Str.Infrastructure.Persistence;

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

/// <summary>Qué hace el handler de prueba con cada mensaje del inbox y con qué mensajes lo llamaron.</summary>
public sealed class InboxScript
{
    public ConcurrentQueue<long> Calls { get; } = new();

    /// <summary>
    /// Corre dentro de la transacción del mensaje. Por omisión registra un lote con la clave del mensaje como código,
    /// que es un cambio de dominio que solo debe quedar si el mensaje se confirma.
    /// </summary>
    public Func<InboxItem, StrDbContext, IRealtimeNotifier, Task> Handle { get; set; } = (item, db, notifier) =>
    {
        db.Lots.Add(new Lot(item.MessageKey, DateTimeOffset.UtcNow));
        notifier.Queue("changed", new { kind = "lot" });
        return Task.CompletedTask;
    };
}

public sealed class ScriptedInboxHandler(InboxScript script, StrDbContext db, IRealtimeNotifier notifier) : IInboxHandler
{
    public const string SourceName = "prueba";

    public string Source => SourceName;

    public Task HandleAsync(InboxItem item, CancellationToken ct)
    {
        script.Calls.Enqueue(item.Id);
        return script.Handle(item, db, notifier);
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
    /// <summary>La misma composición que la API para los workers, con el handler, el ERP y el notificador de prueba.</summary>
    public static ServiceProvider Build(
        PostgresFixture pg, NotificationProbe probe, InboxScript? inbox = null, OutboxScript? outbox = null)
    {
        var services = new ServiceCollection();
        services.AddDbContext<StrDbContext>(o => o.UseNpgsql(pg.ConnectionString));
        services.AddSingleton(probe);
        services.AddScoped<IRealtimeNotifier, ProbeNotifier>();
        services.AddSingleton(inbox ?? new InboxScript());
        services.AddScoped<IInboxHandler, ScriptedInboxHandler>();
        services.AddSingleton(outbox ?? new OutboxScript());
        services.AddScoped<IErpPublisher, ScriptedErpPublisher>();
        return services.BuildServiceProvider();
    }
}
