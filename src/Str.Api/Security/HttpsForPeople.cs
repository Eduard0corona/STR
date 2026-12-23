namespace Str.Api.Security;

/// <summary>
/// Con Auth:RequireHttps, las personas usan STR por HTTPS: quien abra el dashboard por el puerto HTTP (5080) va a HTTPS
/// antes de escribir su contraseña, que por HTTP viajaría en claro (y la cookie, que es Secure, ni siquiera serviría).
/// El PLC y el Sizer siguen por HTTP: /integrations y /health no se tocan.
/// </summary>
public static class HttpsForPeople
{
    public const string HttpsUrlKey = "Kestrel:Endpoints:Https:Url";

    /// <summary>El puerto HTTPS configurado, o null si STR no escucha HTTPS (entonces no hay a dónde mandar).</summary>
    public static int? PortFrom(IConfiguration config) =>
        Uri.TryCreate(config[HttpsUrlKey]?.Replace("0.0.0.0", "localhost").Replace("*", "localhost").Replace("+", "localhost"),
            UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
            ? url.Port
            : null;

    /// <summary>Qué hacer con un request: null si sigue; si no, la URL HTTPS a la que va (GET y HEAD) o "" (lo demás).</summary>
    public static string? Decide(HttpRequest request, int? httpsPort)
    {
        if (request.IsHttps || httpsPort is null) return null;
        if (request.Path.StartsWithSegments("/integrations") || request.Path.StartsWithSegments("/health")) return null;
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)) return "";
        var host = httpsPort == 443 ? request.Host.Host : $"{request.Host.Host}:{httpsPort}";
        return $"https://{host}{request.PathBase}{request.Path}{request.QueryString}";
    }

    public static void Use(WebApplication app)
    {
        if (!app.Configuration.GetValue(AuthSetup.RequireHttpsKey, true)) return;
        var port = PortFrom(app.Configuration);
        if (port is null) return;
        app.Use(async (context, next) =>
        {
            switch (Decide(context.Request, port))
            {
                case null:
                    await next();
                    break;
                case "":
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "STR se usa por https." });
                    break;
                case var target:
                    // Temporal: si cambia el puerto o se quita HTTPS, el navegador no se queda con la redirección.
                    context.Response.Redirect(target, permanent: false, preserveMethod: true);
                    break;
            }
        });
    }
}
