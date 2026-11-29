using Microsoft.AspNetCore.SignalR;
using Str.Application.Abstractions;

namespace Str.Api.Hubs;

public sealed class MonitorHub : Hub;

/// <summary>Uno por operación (scoped): acumula los avisos y los envía al confirmar.</summary>
public sealed class SignalRNotifier(IHubContext<MonitorHub> hub) : IRealtimeNotifier
{
    private readonly List<(string Name, object Payload)> _pending = [];

    public void Queue(string eventName, object payload) => _pending.Add((eventName, payload));

    public async Task FlushAsync(CancellationToken ct)
    {
        var batch = _pending.ToList();
        _pending.Clear();
        foreach (var (name, payload) in batch)
            await hub.Clients.All.SendAsync(name, payload, ct);
    }
}
