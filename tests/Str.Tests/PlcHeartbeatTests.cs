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
}

/// <summary>
/// El endpoint del latido. No pasa por el inbox: la base de este host apunta a un puerto donde nadie escucha, así que
/// un latido aceptado demuestra que no la tocó. Monta solo los endpoints de integración.
/// </summary>
public sealed class PlcHeartbeatEndpointTests : IAsyncLifetime
{
    private const string Path = "/integrations/plc/v1/heartbeat";
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    // La raíz de contenido es una carpeta vacía, para no leer el appsettings.json que trae la referencia a Str.Api.
    private readonly string _root = Directory.CreateTempSubdirectory("str-heartbeat-").FullName;
    private readonly FakeTimeProvider _time = new(T0);
    private PlcConnectionStatus _status = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _status = new PlcConnectionStatus(_time);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            ContentRootPath = _root,
        });
        builder.WebHost.UseTestServer();
        builder.Services
            .AddDbContext<StrDbContext>(o => o.UseNpgsql("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2"))
            .AddScoped<IInbox>(sp => new EfInbox(sp.GetRequiredService<StrDbContext>()))
            .AddScoped<SizerEventIngestor>()
            .AddScoped<PlcEventIngestor>()
            .AddSingleton(new SizerConnectionStatus(_time))
            .AddSingleton(_status)
            .AddSingleton<TimeProvider>(_time);
        _app = builder.Build();
        Endpoints.MapIntegrations(_app);
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private Task<HttpResponseMessage> PostAsync(string body) =>
        _client.PostAsync(Path, new StringContent(body, Encoding.UTF8, "application/json"));

    private static async Task<string> ErrorOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;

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
    public async Task A_new_station_past_the_limit_is_refused()
    {
        for (var i = 0; i < PlcConnectionStatus.MaxStations; i++)
            _status.HeartbeatReceived($"estacion-{i}");

        var refused = await PostAsync("""{"station":"una-mas"}""");
        var known = await PostAsync("""{"station":"estacion-0"}""");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains($"{PlcConnectionStatus.MaxStations} estaciones", await ErrorOf(refused));
        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
    }
}
