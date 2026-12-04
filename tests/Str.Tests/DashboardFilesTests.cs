using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Str.Api;

namespace Str.Tests;

/// <summary>
/// En planta la API sirve el dashboard compilado. Si esto se rompe, se descubre en planta: el dashboard no carga, o
/// tras actualizar STR el navegador sigue con un index.html viejo que pide assets que ya no existen.
/// Prueban DashboardFiles.Use por sí solo, como DatabaseStartupTests prueba DatabaseStartup. Que Program.cs lo llame
/// antes de arrancar no lo cubren: eso se probó a mano en un contenedor (ADR 0015).
/// </summary>
public sealed class DashboardFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("str-dashboard-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // La raíz de contenido es la carpeta temporal, para no leer el appsettings.json que trae la referencia a Str.Api.
    private WebApplication Build(string? webRoot)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            ContentRootPath = _root,
        });
        builder.WebHost.UseTestServer();
        if (webRoot is not null) builder.Configuration[DashboardFiles.RootKey] = webRoot;
        return builder.Build();
    }

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public async Task Use_throws_when_web_root_has_no_index_html()
    {
        var web = Path.Combine(_root, "web");
        Directory.CreateDirectory(web);
        await using var app = Build(web);

        var error = Assert.Throws<InvalidOperationException>(() => DashboardFiles.Use(app));

        Assert.Contains(web, error.Message);
        Assert.Contains("index.html", error.Message);
    }

    [Fact]
    public async Task Root_serves_index_html_without_cache_and_hashed_assets_keep_the_default()
    {
        Write("web/index.html", "<!doctype html><title>STR</title>");
        Write("web/assets/index-abc123.js", "console.log('str');");
        await using var app = Build(Path.Combine(_root, "web"));
        DashboardFiles.Use(app);
        await app.StartAsync();
        var client = app.GetTestClient();

        var index = await client.GetAsync("/");
        var asset = await client.GetAsync("/assets/index-abc123.js");

        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
        Assert.Contains("<title>STR</title>", await index.Content.ReadAsStringAsync());
        Assert.Equal("no-cache", index.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Null(asset.Headers.CacheControl);
    }

    [Fact]
    public async Task Without_web_root_it_serves_nothing_not_even_wwwroot()
    {
        // wwwroot es la carpeta que ASP.NET Core serviría por omisión: sin Web:Root no debe salir nada de ahí.
        Write("wwwroot/index.html", "<!doctype html><title>otro</title>");
        await using var app = Build(webRoot: null);
        DashboardFiles.Use(app);
        await app.StartAsync();

        var client = app.GetTestClient();

        // Se piden los dos: sin UseDefaultFiles, / sale 404 aunque se sirva wwwroot.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/index.html")).StatusCode);
    }
}
