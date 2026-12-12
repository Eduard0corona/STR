using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Str.Api;
using Str.Application.Abstractions;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// El endpoint del callback es lo único que sabe que el Sizer alcanzó a STR: el inbox no lo distingue, porque la
/// recuperación con GetEvents también entra ahí. Si dejara de avisarlo, la vista Técnico culparía a la red con el
/// callback sano. Montan solo los endpoints de integración, con el inbox real.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class SizerCallbackEndpointTests(PostgresFixture pg) : IAsyncLifetime
{
    private const string Path = "/integrations/sizer/events";
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(T0);
    private SizerConnectionStatus _status = null!;
    private IntegrationEndpointsHost _host = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        _status = new SizerConnectionStatus(_time);
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status);
        _client = _host.Client;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<HttpResponseMessage> PostAsync(string body) =>
        _client.PostAsync(Path, new StringContent(body, Encoding.UTF8, "application/json"));

    [Fact]
    public async Task An_event_by_the_callback_is_stored_and_records_that_the_sizer_reached_str()
    {
        _time.Advance(TimeSpan.FromMinutes(3));

        var response = await PostAsync(
            """{"Id":7,"EventName":"BatchChange","EventTime":"2026-12-08T07:00:00","EventArgs":{"BatchId":"7"}}""");

        response.EnsureSuccessStatusCode();
        Assert.Equal(T0.AddMinutes(3), _status.Snapshot().LastCallbackAt);
        await using var db = pg.CreateContext();
        var stored = Assert.Single(await db.Inbox.ToListAsync());
        Assert.Equal(SizerEventIngestor.Source, stored.Source);
        Assert.Equal(7, stored.SourceSequence);
    }

    [Fact]
    public async Task A_body_str_does_not_recognize_still_counts_as_reaching_str()
    {
        // La salud mide si la red deja pasar al Sizer, no si STR entiende lo que mandó.
        Assert.Null(_status.Snapshot().LastCallbackAt);

        var response = await PostAsync("no es un evento");

        response.EnsureSuccessStatusCode();
        Assert.Equal(T0, _status.Snapshot().LastCallbackAt);
        Assert.Null(_status.Snapshot().LastLateRecoveryAt);
    }
}
