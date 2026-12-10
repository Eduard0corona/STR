using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Str.Tests;

/// <summary>
/// PostgreSQL real en un contenedor: las reglas dependen de índices únicos, ON CONFLICT y SKIP LOCKED,
/// que una base en memoria no reproduce. Requiere Docker.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        // El esquema sale de las migraciones, el mismo que se aplica en planta.
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public string ConnectionString => _container.GetConnectionString();

    public StrDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<StrDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task ResetAsync()
    {
        await using var db = CreateContext();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE inbox_messages, outbox_messages, pack_lots, outbound_bins, packs, inbound_bins, lots, service_runs, inbox_recovery_cursors RESTART IDENTITY CASCADE");
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}

public sealed class FakeSizerGateway : ISizerGateway
{
    private int _nextId = 100;

    public List<SizerBatchInfo> Current { get; } = [];
    public List<string> ChangeBatchCalls { get; } = [];
    public bool RejectChanges { get; set; }

    public Task<string> GetStagedBatchesJsonAsync(CancellationToken ct) => Task.FromResult("{}");

    public Task<string> GetOutletsJsonAsync(CancellationToken ct) => Task.FromResult("[]");

    public Task<IReadOnlyList<SizerBatchInfo>> GetCurrentBatchesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SizerBatchInfo>>(Current.ToList());

    public Task<int> ChangeBatchAsync(string batchName, CancellationToken ct)
    {
        ChangeBatchCalls.Add(batchName);
        if (RejectChanges) return Task.FromResult(-1);

        var id = _nextId++;
        Current.Add(new SizerBatchInfo(id, Guid.NewGuid(), batchName));
        return Task.FromResult(id);
    }
}

public sealed class RecordingNotifier : IRealtimeNotifier
{
    public List<string> Queued { get; } = [];

    public void Queue(string eventName, object payload) => Queued.Add(eventName);

    public Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
}
