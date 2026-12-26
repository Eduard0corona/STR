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

    private const string Key = "clave-del-callback-de-prueba-0123456789";
    private const string Event = """{"Id":7,"EventName":"BatchChange","EventTime":"2026-12-08T07:00:00","EventArgs":{"BatchId":"7"}}""";

    private async Task<HttpClient> HostWithKey()
    {
        await _host.DisposeAsync();
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status,
            sizerCallbackUrl: $"http://172.16.50.130:5080{Path}/{Key}");
        return _host.Client;
    }

    [Fact]
    public async Task With_a_key_the_callback_on_its_route_is_stored()
    {
        var client = await HostWithKey();

        var response = await client.PostAsync($"{Path}/{Key}", new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Single(await db.Inbox.ToListAsync());
        Assert.NotNull(_status.Snapshot().LastCallbackAt);
    }

    [Fact]
    public async Task With_a_key_a_wrong_key_is_401_and_nothing_is_stored()
    {
        var client = await HostWithKey();

        var response = await client.PostAsync($"{Path}/otra-clave", new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Empty(await db.Inbox.ToListAsync());
        // Un request con la clave equivocada no es el Sizer: no cuenta como que el callback funciona.
        Assert.Null(_status.Snapshot().LastCallbackAt);
    }

    [Theory]
    [InlineData("upper")]
    [InlineData("last-char")]
    public async Task A_wrong_key_of_the_same_length_is_401(string variant)
    {
        // Del mismo largo que la buena: la comparación tiene que ver cada carácter, con mayúsculas.
        var client = await HostWithKey();
        var wrong = variant == "upper" ? Key.ToUpperInvariant() : Key[..^1] + "x";

        var response = await client.PostAsync($"{Path}/{wrong}", new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Empty(await db.Inbox.ToListAsync());
        Assert.Null(_status.Snapshot().LastCallbackAt);
    }

    [Fact]
    public async Task An_oversized_request_cannot_split_the_log_line_with_its_path()
    {
        // La ruta la escribe quien manda el request: un %0A no puede abrir en el journal un renglón que parezca de STR.
        var logs = new CollectingLoggerProvider();
        await _host.DisposeAsync();
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status, logs: logs);

        var response = await _host.Client.PostAsync("/integrations/plc/x%0ACallback%20del%20Sizer%20recibido%20desde%201.2.3.4.",
            new StringContent(new string('x', (int)IntegrationLimits.MaxBodyBytes + 1), Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var line = Assert.Single(logs.Lines, l => l.Contains("KB a "));
        Assert.DoesNotContain('\n', line.TrimEnd());
    }

    [Fact]
    public async Task The_key_never_reaches_the_log()
    {
        // Con los filtros de Program.cs (LoggingSetup): la clave buena, una equivocada y un cuerpo de más de 64 KB.
        var logs = new CollectingLoggerProvider();
        await _host.DisposeAsync();
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status,
            sizerCallbackUrl: $"http://172.16.50.130:5080{Path}/{Key}", logs: logs);
        var wrong = Key[..^1] + "x";

        var ok = await _host.Client.PostAsync($"{Path}/{Key}", new StringContent(Event, Encoding.UTF8, "application/json"));
        var bad = await _host.Client.PostAsync($"{Path}/{wrong}", new StringContent(Event, Encoding.UTF8, "application/json"));
        var big = await _host.Client.PostAsync($"{Path}/{Key}",
            new StringContent(new string('x', (int)IntegrationLimits.MaxBodyBytes + 1), Encoding.UTF8, "application/json"));

        Assert.Equal((System.Net.HttpStatusCode.OK, System.Net.HttpStatusCode.Unauthorized, System.Net.HttpStatusCode.RequestEntityTooLarge),
            (ok.StatusCode, bad.StatusCode, big.StatusCode));
        Assert.Contains(logs.Lines, l => l.Contains("Callback del Sizer recibido"));
        Assert.Contains(logs.Lines, l => l.Contains("clave equivocada"));
        Assert.DoesNotContain(logs.Lines, l => l.Contains(Key[..^1]));
    }

    [Fact]
    public async Task With_a_key_the_route_without_key_is_404_and_nothing_is_stored()
    {
        var client = await HostWithKey();

        var response = await client.PostAsync(Path, new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Empty(await db.Inbox.ToListAsync());
    }

    [Fact]
    public async Task Without_a_key_configured_a_route_with_key_is_404()
    {
        var response = await _client.PostAsync($"{Path}/cualquiera", new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_key_with_a_slash_works_on_its_route()
    {
        await _host.DisposeAsync();
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status,
            sizerCallbackUrl: $"http://172.16.50.130:5080{Path}/Ab3/xYz+clave=base64-0123456789abcd");

        var response = await _host.Client.PostAsync($"{Path}/Ab3/xYz+clave=base64-0123456789abcd", new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task With_a_key_and_a_trailing_slash_the_callback_is_stored()
    {
        // STR le da al Sizer la URL tal cual; si termina en «/», el Sizer manda con esa «/».
        await _host.DisposeAsync();
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status,
            sizerCallbackUrl: $"http://172.16.50.130:5080{Path}/{Key}/");

        var response = await _host.Client.PostAsync($"{Path}/{Key}/", new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Single(await db.Inbox.ToListAsync());
    }

    [Fact]
    public async Task A_key_of_exactly_the_minimum_length_is_accepted()
    {
        var key = new string('k', SizerOptions.MinCallbackKeyLength);
        await _host.DisposeAsync();
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status,
            sizerCallbackUrl: $"http://172.16.50.130:5080{Path}/{key}");

        var response = await _host.Client.PostAsync($"{Path}/{key}", new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Single(await db.Inbox.ToListAsync());
    }

    [Theory]
    [InlineData("CLAVE")]
    [InlineData("corta-de-23-caracteres!")]
    public async Task A_short_key_or_the_template_placeholder_is_rejected(string key)
    {
        // «CLAVE» es el marcador de deploy/str.env.example: está en el repositorio, no es una clave.
        await _host.DisposeAsync();
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status,
            sizerCallbackUrl: $"http://172.16.50.130:5080{Path}/{key}");

        var withKey = await _host.Client.PostAsync($"{Path}/{key}", new StringContent(Event, Encoding.UTF8, "application/json"));
        var withoutKey = await _host.Client.PostAsync(Path, new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, withKey.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, withoutKey.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Empty(await db.Inbox.ToListAsync());
    }

    [Fact]
    public async Task An_unreadable_callback_url_keeps_the_route_without_key_closed()
    {
        await _host.DisposeAsync();
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status,
            sizerCallbackUrl: "http://172.16.50.130:5080/str/integrations/sizer/events/clave");

        var response = await _host.Client.PostAsync(Path, new StringContent(Event, Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Empty(await db.Inbox.ToListAsync());
    }

    [Fact]
    public async Task A_chunked_plc_v1_body_over_64_KB_is_413_and_not_503()
    {
        // 503 le dice al PLC «reenvíalo», y lo reenviaría de su CSV para siempre.
        await _host.DisposeAsync();
        var rejections = InMemoryRejectedRequestLog.Plc(_time);
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status, rejections: rejections,
            kestrel: true);
        var content = new StreamContent(new MemoryStream(new byte[(int)IntegrationLimits.MaxBodyBytes + 1]));
        content.Headers.ContentLength = null;
        var request = new HttpRequestMessage(HttpMethod.Post, "/integrations/plc/v1/reception/reads") { Content = content };
        request.Headers.TransferEncodingChunked = true;

        var response = await _host.Client.SendAsync(request);

        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        // Queda en los rechazos que muestra la vista Técnico, como un 400.
        Assert.Contains(await rejections.RecentAsync(10, CancellationToken.None), r => r.StatusCode == 413 && r.Endpoint.Contains("/reception/reads"));
    }

    [Fact]
    public async Task A_plc_body_over_64_KB_with_its_length_is_413_and_recorded()
    {
        await _host.DisposeAsync();
        var rejections = InMemoryRejectedRequestLog.Plc(_time);
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status, rejections: rejections);

        var response = await _host.Client.PostAsync("/integrations/plc/v1/reception/reads",
            new StringContent(new string('x', (int)IntegrationLimits.MaxBodyBytes + 1), Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains(await rejections.RecentAsync(10, CancellationToken.None), r => r.StatusCode == 413);
    }

    [Fact]
    public async Task An_oversized_request_to_a_made_up_plc_path_is_recorded_clean_and_short()
    {
        // La ruta la decide quien manda: no puede partir una línea del diagnóstico ni pasar del largo de la columna.
        await _host.DisposeAsync();
        var rejections = InMemoryRejectedRequestLog.Plc(_time);
        _host = await IntegrationEndpointsHost.StartAsync(pg.ConnectionString, _time, sizer: _status, rejections: rejections);
        var path = "/integrations/plc/" + new string('a', 150) + "%0Arenglon-falso";

        var response = await _host.Client.PostAsync(path,
            new StringContent(new string('x', (int)IntegrationLimits.MaxBodyBytes + 1), Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var rejection = Assert.Single(await rejections.RecentAsync(10, CancellationToken.None));
        Assert.True(rejection.Endpoint.Length <= 100, rejection.Endpoint);
        Assert.DoesNotContain('\n', rejection.Endpoint);
    }

    [Fact]
    public async Task An_integration_body_over_64_KB_is_413_and_not_stored()
    {
        var big = new string('x', (int)IntegrationLimits.MaxBodyBytes + 1);

        var response = await PostAsync(big);

        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        await using var db = pg.CreateContext();
        Assert.Empty(await db.Inbox.ToListAsync());
    }

}

/// <summary>De dónde sale la clave del callback y cómo se oculta.</summary>
public sealed class SizerCallbackKeyTests
{
    [Theory]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events/abc123", "abc123")]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events/abc123/", "abc123")]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events", null)]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events/", null)]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events/a/b", "a/b")]
    [InlineData("http://172.16.50.130:5080/INTEGRATIONS/Sizer/events/abc123", "abc123")]
    [InlineData("http://172.16.50.130:5080/otra/ruta/abc123", null)]
    [InlineData("", null)]
    public void The_key_is_what_follows_the_callback_path(string url, string? key) =>
        Assert.Equal(key, new SizerOptions { CallbackUrl = url }.CallbackKey);

    [Theory]
    [InlineData("", true)]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events", true)]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events/", true)]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events/abc123", false)]
    // Ni sin clave ni con una legible: quien la escribió cree tener una clave, así que no se abre la ruta sin clave.
    [InlineData("http://172.16.50.130:5080/str/integrations/sizer/events/abc123", false)]
    [InlineData("no es una url", false)]
    public void Only_no_url_or_the_bare_path_accept_the_callback_without_key(string url, bool accepts)
    {
        var options = new SizerOptions { CallbackUrl = url };
        Assert.Equal(accepts, options.AcceptsCallbackWithoutKey);
    }

    [Theory]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/event/clave-secreta")]
    [InlineData("http://172.16.50.130:5080/str/integrations/sizer/events/clave-secreta")]
    [InlineData("http://usuario:pw@172.16.50.130:5080/Integrations/Sizer/Events/clave-secreta")]
    public void An_unreadable_or_differently_cased_callback_url_does_not_show_its_key(string url)
    {
        var safe = Str.Api.Status.StatusConfig.SafeCallbackUrl(url);

        Assert.DoesNotContain("clave-secreta", safe);
        Assert.DoesNotContain("pw", safe);
        Assert.EndsWith("/****", safe);
    }

    [Fact]
    public void The_status_shows_the_callback_url_without_its_key()
    {
        var safe = Str.Api.Status.StatusConfig.SafeCallbackUrl("http://172.16.50.130:5080/integrations/sizer/events/clave-secreta");

        Assert.Equal("http://172.16.50.130:5080/integrations/sizer/events/****", safe);
    }
}

/// <summary>Junta en memoria todo lo que se escribe en el log, con su categoría, para buscar un secreto.</summary>
public sealed class CollectingLoggerProvider : Microsoft.Extensions.Logging.ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

    public IReadOnlyCollection<string> Lines => _lines;

    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

    public void Dispose() { }

    private sealed class Logger(string category, System.Collections.Concurrent.ConcurrentQueue<string> lines)
        : Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
    }
}
