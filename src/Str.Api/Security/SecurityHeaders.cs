namespace Str.Api.Security;

/// <summary>
/// Encabezados que el navegador aplica al dashboard. Todo es del mismo origen (la API sirve el dashboard y SignalR), así
/// que la política de contenido solo permite 'self'. HSTS va solo por HTTPS: por HTTP el navegador lo ignora, y el puerto
/// de integraciones sigue en HTTP mientras el PLC y el Sizer no hablen HTTPS (docs/superpowers/specs, seguridad).
/// </summary>
public static class SecurityHeaders
{
    private const string ContentPolicy =
        "default-src 'self'; connect-src 'self'; img-src 'self' data:; style-src 'self'; frame-ancestors 'none'";

    public static void Use(WebApplication app) => app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            if (context.Request.IsHttps) headers.StrictTransportSecurity = "max-age=31536000";
            headers.XFrameOptions = "DENY";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers.ContentSecurityPolicy = ContentPolicy;
            return Task.CompletedTask;
        });
        await next();
    });
}
