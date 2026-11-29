namespace Str.Application.Abstractions;

public sealed record SizerBatchInfo(int Id, Guid Guid, string Name);

/// <summary>Puerto hacia SizerService.</summary>
public interface ISizerGateway
{
    Task<string> GetStagedBatchesJsonAsync(CancellationToken ct);
    Task<string> GetOutletsJsonAsync(CancellationToken ct);
    Task<IReadOnlyList<SizerBatchInfo>> GetCurrentBatchesAsync(CancellationToken ct);

    /// <summary>Cambia de lote en toda la máquina. Devuelve el id del lote, o -1 si el Sizer lo rechazó.</summary>
    Task<int> ChangeBatchAsync(string batchName, CancellationToken ct);
}

/// <summary>Puerto hacia SizerEventService.</summary>
public interface ISizerEventGateway
{
    Task<bool> SubscribeAsync(string eventName, string callbackUri, CancellationToken ct);
    Task<bool> UnsubscribeAsync(string eventName, string callbackUri, CancellationToken ct);
    Task<long> GetLastEventIdAsync(string eventName, CancellationToken ct);
    Task<string> GetEventsJsonAsync(string eventName, long from, long to, CancellationToken ct);
}
