using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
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

/// <summary>Lo que STR recuerda del latido del PLC: el último de cada estación, con tope de estaciones.</summary>
public sealed class PlcConnectionStatusTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Each_station_keeps_only_its_latest_heartbeat_ordered_by_name()
    {
        var time = new FakeTimeProvider(T0);
        var status = new PlcConnectionStatus(time);
        Assert.Empty(status.Snapshot());

        status.HeartbeatReceived("recepcion-1");
        time.Advance(TimeSpan.FromSeconds(10));
        status.HeartbeatReceived("binfiller-3");
        status.HeartbeatReceived("recepcion-1");

        Assert.Equal(
            [new PlcHeartbeat("binfiller-3", T0.AddSeconds(10)), new PlcHeartbeat("recepcion-1", T0.AddSeconds(10))],
            status.Snapshot());
    }

    [Fact]
    public void A_new_station_past_the_limit_is_refused_but_the_known_ones_keep_updating()
    {
        var time = new FakeTimeProvider(T0);
        var status = new PlcConnectionStatus(time);
        for (var i = 0; i < PlcConnectionStatus.MaxStations; i++)
            Assert.True(status.HeartbeatReceived($"estacion-{i}"));

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.False(status.HeartbeatReceived("una-mas"));
        Assert.True(status.HeartbeatReceived("estacion-0"));

        var snapshot = status.Snapshot();
        Assert.Equal(PlcConnectionStatus.MaxStations, snapshot.Count);
        Assert.DoesNotContain(snapshot, h => h.Station == "una-mas");
        Assert.Equal(T0.AddSeconds(5), snapshot.Single(h => h.Station == "estacion-0").ReceivedAt);
    }

    [Fact]
    public void With_configured_stations_only_those_are_accepted_and_others_cannot_crowd_them_out()
    {
        // El endpoint no pide clave: sin la lista, cualquiera en la red llenaría el tope con nombres inventados.
        var time = new FakeTimeProvider(T0);
        var status = new PlcConnectionStatus(time, ["recepcion-1", "binfiller-3"]);

        for (var i = 0; i < PlcConnectionStatus.MaxStations + 5; i++)
            Assert.False(status.HeartbeatReceived($"inventada-{i}"));
        Assert.True(status.HeartbeatReceived("recepcion-1"));
        Assert.True(status.HeartbeatReceived("binfiller-3"));

        Assert.False(status.Accepts("inventada-0"));
        Assert.Equal(new[] { "binfiller-3", "recepcion-1" }, status.Snapshot().Select(h => h.Station));
    }

    [Fact]
    public void A_forgotten_station_is_gone_until_its_next_heartbeat_and_frees_its_place()
    {
        var time = new FakeTimeProvider(T0);
        var status = new PlcConnectionStatus(time);
        for (var i = 0; i < PlcConnectionStatus.MaxStations; i++)
            status.HeartbeatReceived($"estacion-{i}");

        Assert.True(status.Forget("estacion-0"));
        Assert.False(status.Forget("estacion-0"));
        Assert.False(status.Forget("nunca-llego"));
        Assert.DoesNotContain(status.Snapshot(), h => h.Station == "estacion-0");

        // Con el tope lleno, su lugar queda para la siguiente estación que mande latido, y vuelve como cualquier otra.
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(status.HeartbeatReceived("estacion-0"));
        Assert.Equal(T0.AddSeconds(10), status.Snapshot().Single(h => h.Station == "estacion-0").ReceivedAt);
        Assert.Equal(PlcConnectionStatus.MaxStations, status.Snapshot().Count);
    }
}

/// <summary>
/// El endpoint del latido. No pasa por el inbox: la base de este host apunta a un puerto donde nadie escucha, así que
/// un latido aceptado demuestra que no la tocó. Monta solo los endpoints de integración.
/// </summary>
public sealed class PlcHeartbeatEndpointTests : IAsyncLifetime
{
    private const string Path = "/integrations/plc/v1/heartbeat";
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(T0);
    private PlcConnectionStatus _status = null!;
    private PlcRejections _rejections = null!;
    private IntegrationEndpointsHost _host = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _status = new PlcConnectionStatus(_time);
        _rejections = InMemoryRejectedRequestLog.Plc(_time);
        _host = await IntegrationEndpointsHost.StartAsync(
            "Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2", _time, plc: _status,
            rejections: _rejections);
        _client = _host.Client;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<HttpResponseMessage> PostAsync(string body) =>
        _client.PostAsync(Path, new StringContent(body, Encoding.UTF8, "application/json"));

    private static async Task<string> ErrorOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;

    [Fact]
    public async Task With_configured_stations_an_unknown_station_is_400_and_recorded()
    {
        await _host.DisposeAsync();
        _status = new PlcConnectionStatus(_time, ["recepcion-1"]);
        _host = await IntegrationEndpointsHost.StartAsync(
            "Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2", _time, plc: _status,
            rejections: _rejections);
        _client = _host.Client;

        var unknown = await PostAsync("""{"station":"inventada","sentAt":"2026-12-11T03:00:05-07:00"}""");
        var known = await PostAsync("""{"station":"recepcion-1","sentAt":"2026-12-11T03:00:05-07:00"}""");

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Contains("Plc:Stations", await ErrorOf(unknown));
        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        Assert.Equal("recepcion-1", Assert.Single(_status.Snapshot()).Station);
        Assert.Equal("inventada", Assert.Single(await _rejections.RecentAsync(10, CancellationToken.None)).Station);
    }

    [Fact]
    public async Task A_heartbeat_records_its_station_and_answers_with_the_server_time()
    {
        _time.Advance(TimeSpan.FromSeconds(7));

        var response = await PostAsync("""{"station":"recepcion-1","sentAt":"2026-12-11T03:00:05-07:00"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(T0.AddSeconds(7), body.GetProperty("serverTime").GetDateTimeOffset());
        Assert.Equal([new PlcHeartbeat("recepcion-1", T0.AddSeconds(7))], _status.Snapshot());
    }

    [Fact]
    public async Task A_station_removed_from_the_dashboard_comes_back_with_its_next_heartbeat()
    {
        await PostAsync("""{"station":"recepcion-1"}""");
        await PostAsync("""{"station":"plc"}""");

        var removed = await _client.DeleteAsync("/api/plc/heartbeats?station=recepcion-1");
        var again = await _client.DeleteAsync("/api/plc/heartbeats?station=recepcion-1");

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        var body = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("STR no tiene latido de esa estación.", body.GetProperty("error").GetString());
        // Lo que el dashboard usa para no confundirlo con el 404 de una ruta que no existe.
        Assert.True(body.GetProperty("missing").GetBoolean());
        Assert.Equal(["plc"], _status.Snapshot().Select(h => h.Station));

        _time.Advance(TimeSpan.FromSeconds(10));
        await PostAsync("""{"station":"recepcion-1"}""");
        Assert.Equal(T0.AddSeconds(10), _status.Snapshot().Single(h => h.Station == "recepcion-1").ReceivedAt);
    }

    [Theory]
    // PlcIds acepta estas estaciones; en la ruta, el navegador las tomaría como segmentos de punto.
    [InlineData(".", "%2E")]
    [InlineData("..", "..")]
    public async Task A_station_named_like_a_dot_segment_can_be_removed_too(string station, string encoded)
    {
        Assert.Equal(HttpStatusCode.OK, (await PostAsync($$"""{"station":"{{station}}"}""")).StatusCode);

        var removed = await _client.DeleteAsync($"/api/plc/heartbeats?station={encoded}");

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Empty(_status.Snapshot());
    }

    [Fact]
    public async Task Removing_without_a_station_is_refused()
    {
        var response = await _client.DeleteAsync("/api/plc/heartbeats");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Falta station.", await ErrorOf(response));
    }

    [Fact]
    public async Task SentAt_is_optional()
    {
        var response = await PostAsync("""{"station":"plc"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("plc", Assert.Single(_status.Snapshot()).Station);
    }

    [Theory]
    [InlineData("no es json", "JSON inválido")]
    [InlineData("""{"sentAt":"2026-12-11T03:00:05-07:00"}""", "Falta station.")]
    [InlineData("""{"station":"  "}""", "Falta station.")]
    [InlineData("""{"station":"recepción 1"}""", "station lleva de 1 a 64 caracteres")]
    [InlineData("""{"station":"<b>plc</b>"}""", "station lleva de 1 a 64 caracteres")]
    [InlineData("""{"station":"plc","sentAt":"ayer"}""", "JSON inválido")]
    // En .NET, «$» también acepta un salto de línea al final: «plc\n» sería otra estación y rompería el diagnóstico.
    [InlineData("""{"station":"plc\n"}""", "station lleva de 1 a 64 caracteres")]
    [InlineData("""{"station":"plc\r\n"}""", "station lleva de 1 a 64 caracteres")]
    public async Task A_malformed_heartbeat_is_refused_with_the_reason_and_records_nothing(string body, string reason)
    {
        var response = await PostAsync(body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, await ErrorOf(response));
        Assert.Empty(_status.Snapshot());
        // Queda a la vista en la vista Técnico, con la estación que trajo, sin caracteres de control.
        var rejection = Assert.Single((await _rejections.RecentAsync(50, default)));
        Assert.Equal("POST /integrations/plc/v1/heartbeat", rejection.Endpoint);
        Assert.Contains(reason, rejection.Reason);
        Assert.DoesNotContain(rejection.Station ?? "", char.IsControl);
    }

    [Fact]
    public async Task A_refused_station_is_shown_as_it_came_without_its_line_break()
    {
        await PostAsync("""{"station":"plc\n"}""");

        Assert.Equal("plc?", Assert.Single((await _rejections.RecentAsync(50, default))).Station);
    }

    [Fact]
    public async Task A_station_name_can_have_up_to_64_characters()
    {
        var longest = new string('a', 64);

        var accepted = await PostAsync($$"""{"station":"{{longest}}"}""");
        var tooLong = await PostAsync($$"""{"station":"{{longest}}b"}""");

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Contains("station lleva de 1 a 64 caracteres", await ErrorOf(tooLong));
        Assert.Equal(longest, Assert.Single(_status.Snapshot()).Station);
    }

    [Fact]
    public async Task A_new_station_past_the_limit_is_refused_until_one_is_removed()
    {
        for (var i = 0; i < PlcConnectionStatus.MaxStations; i++)
            _status.HeartbeatReceived($"estacion-{i}");

        var refused = await PostAsync("""{"station":"una-mas"}""");
        var known = await PostAsync("""{"station":"estacion-0"}""");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var error = await ErrorOf(refused);
        Assert.Contains($"{PlcConnectionStatus.MaxStations} estaciones", error);
        // El motivo queda en la vista Técnico: tiene que decir que basta con quitar una, sin reiniciar STR.
        Assert.Contains("«Quitar»", error);
        Assert.Equal(HttpStatusCode.OK, known.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _client.DeleteAsync("/api/plc/heartbeats?station=estacion-31")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("""{"station":"una-mas"}""")).StatusCode);
    }
}
