using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>
/// Los encabezados que protegen al dashboard en el navegador: sin marcos ajenos, sin adivinar tipos y solo contenido del
/// mismo origen. HSTS solo por HTTPS: por HTTP el navegador lo ignora y el puerto de integraciones sigue en HTTP.
/// </summary>
public sealed class SecurityHeadersTests : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("str-headers-").FullName;
    private WebApplication? _app;

    private async Task<HttpClient> StartAsync(string baseAddress)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            ContentRootPath = _root,
        });
        builder.WebHost.UseTestServer(o => o.BaseAddress = new Uri(baseAddress));
        _app = builder.Build();
        SecurityHeaders.Use(_app);
        _app.MapGet("/x", () => "ok");
        await _app.StartAsync();
        return _app.GetTestClient();
    }

    [Fact]
    public async Task Https_responses_carry_the_security_headers()
    {
        var client = await StartAsync("https://localhost/");

        var response = await client.GetAsync("/x");

        Assert.Equal("max-age=31536000", response.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal(
            "default-src 'self'; connect-src 'self'; img-src 'self' data:; style-src 'self'; frame-ancestors 'none'",
            response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task Http_responses_do_not_carry_hsts()
    {
        var client = await StartAsync("http://localhost/");

        var response = await client.GetAsync("/x");

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }
}
