using Microsoft.AspNetCore.Http.Features;

namespace Str.Api;

/// <summary>
/// Un tope al cuerpo de lo que entra por /integrations. Lo que manda el PLC y un evento del Sizer pesan unos cuantos KB;
/// las integraciones no piden sesión, así que sin tope cualquiera en la red podría mandar cuerpos enormes y llenar la
/// memoria o el inbox. El dashboard no pasa por aquí.
/// </summary>
public static class IntegrationLimits
{
    public const long MaxBodyBytes = 64 * 1024;

    public static void Use(WebApplication app) => app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/integrations"))
        {
            // Kestrel corta también un cuerpo sin Content-Length (por partes) al pasar del tope, con 413.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = MaxBodyBytes;
            if (context.Request.ContentLength > MaxBodyBytes)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await context.Response.WriteAsJsonAsync(new { error = $"El cuerpo pasa de {MaxBodyBytes / 1024} KB." });
                return;
            }
        }
        await next();
    });
}
