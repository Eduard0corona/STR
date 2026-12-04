using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Messaging;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// Un mismo evento de lote llega por las dos vías: por callback y por la recuperación con GetEvents. Las formas son
/// las que se vieron en la prueba del simulador (3 de diciembre de 2026): el callback trae EventTime con 7 decimales y
/// GetEvents sin fracción. El inbox real tiene que guardarlo una sola vez.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class SizerEventDeduplicationTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private const string ByCallback =
        """{"Id":2688,"EventName":"BatchChange","EventTime":"2026-12-03T12:55:45.7073429-08:00","EventArgs":{"BatchId":"2693","BatchGuid":"52a143c4-1baa-46b8-b77a-b51500d47802","Stage":"Weigh bridge"}}""";

    private const string ByGetEvents =
        """[{"Id":2688,"EventName":"BatchChange","EventTime":"2026-12-03T12:55:45-08:00","EventArgs":{"BatchId":"2693","BatchGuid":"52a143c4-1baa-46b8-b77a-b51500d47802","Stage":"Weigh bridge"}}]""";

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<int> Ingest(string body)
    {
        await using var db = pg.CreateContext();
        return await new SizerEventIngestor(new EfInbox(db)).IngestAsync(body, Ct);
    }

    private async Task<int> Stored()
    {
        await using var db = pg.CreateContext();
        return await db.Inbox.CountAsync(m => m.EventType == "BatchChange", Ct);
    }

    [Fact]
    public async Task A_batch_change_received_by_callback_and_then_recovered_is_stored_once()
    {
        Assert.Equal(1, await Ingest(ByCallback));
        Assert.Equal(0, await Ingest(ByGetEvents));

        Assert.Equal(1, await Stored());
    }

    [Fact]
    public async Task A_batch_change_recovered_and_then_replayed_by_the_sizer_is_stored_once()
    {
        // Lo que pasó en planta al volver de una caída: primero la recuperación y luego el Sizer reenvía sus callbacks.
        Assert.Equal(1, await Ingest(ByGetEvents));
        Assert.Equal(0, await Ingest(ByCallback));

        Assert.Equal(1, await Stored());
    }
}
