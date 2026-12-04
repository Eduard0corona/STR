using Microsoft.Extensions.FileProviders;

namespace Str.Api;

/// <summary>
/// En planta la API sirve también el dashboard compilado (la carpeta dist de web/), en el mismo origen que la API y
/// SignalR: sin CORS y sin otro servidor web que instalar. En desarrollo no se configura y el dashboard lo sirve Vite.
/// </summary>
public static class DashboardFiles
{
    public const string RootKey = "Web:Root";

    public static void Use(WebApplication app)
    {
        var root = app.Configuration[RootKey];
        if (string.IsNullOrWhiteSpace(root)) return;

        // Mejor no arrancar que arrancar sin dashboard y descubrirlo en planta.
        var full = Path.GetFullPath(root);
        if (!File.Exists(Path.Combine(full, "index.html")))
            throw new InvalidOperationException(
                $"{RootKey} apunta a {full}, pero ahí no está el dashboard compilado (index.html).");

        var files = new PhysicalFileProvider(full);
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = files,
            // Los archivos de assets/ llevan un hash en el nombre; index.html no, y tras actualizar STR el navegador
            // tiene que pedirlo de nuevo para tomar los assets nuevos.
            OnPrepareResponse = ctx =>
            {
                if (ctx.File.Name == "index.html") ctx.Context.Response.Headers.CacheControl = "no-cache";
            },
        });
    }
}
