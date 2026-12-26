using Microsoft.AspNetCore.Http.Features;
using Str.Integrations.Plc;

namespace Str.Api;

/// <summary>
/// Un tope al cuerpo de lo que entra por /integrations. Lo que manda el PLC y un evento del Sizer pesan unos cuantos KB;
/// las integraciones no piden sesión, así que sin tope cualquiera en la red podría mandar cuerpos enormes y llenar la
/// memoria o el inbox. El dashboard no pasa por aquí.
/// </summary>
public static class IntegrationLimits
{
    public const long MaxBodyBytes = 64 * 1024;

    /// <summary>Hasta dónde se escribe en el log la ruta de un request rechazado por su tamaño.</summary>
    public const int MaxLoggedPath = 200;
    private static readonly string TooLarge = $"El cuerpo pasa de {MaxBodyBytes / 1024} KB.";

    public static void Use(WebApplication app) => app.Use(async (context, next) =>
    {
        // También el Simulador: manda lo mismo que el PLC, con el mismo tope.
        if (!context.Request.Path.StartsWithSegments("/integrations") && !context.Request.Path.StartsWithSegments(SimulatorEndpoints.Prefix))
        {
            await next();
            return;
        }
        // Kestrel corta también un cuerpo sin Content-Length (por partes) al pasar del tope, con 413.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaxBodyBytes;
        if (context.Request.ContentLength > MaxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.Response.WriteAsJsonAsync(new { error = TooLarge });
        }
        else
        {
            try
            {
                await next();
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge
                                                     && !context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await context.Response.WriteAsJsonAsync(new { error = TooLarge });
            }
        }
        // Lo cortara aquí o el endpoint (el contrato v1 contesta su propio 413): un request rechazado deja rastro, como
        // los 400 y 409 del PLC, para que una lectura que no entró no se pierda sin que nadie lo vea.
        if (context.Response.StatusCode == StatusCodes.Status413PayloadTooLarge) await RecordAsync(context);
    });

    private static async Task RecordAsync(HttpContext context)
    {
        var request = context.Request;
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(IntegrationLimits).FullName!)
            .LogWarning("Request de más de {Kb} KB a {Path} desde {Ip}: no se guardó.", MaxBodyBytes / 1024,
                // La del callback sin su clave. Las demás las escribe quien manda el request, y Kestrel ya decodificó un
                // %0A: sin limpiarla, partiría la línea del journal y podría fingir otra, como «Callback del Sizer
                // recibido», que la guía de despliegue manda a buscar.
                request.Path.StartsWithSegments(Integrations.Sizer.SizerOptions.CallbackPath)
                    ? Integrations.Sizer.SizerOptions.CallbackPath
                    : PlcRejections.Clean(request.Path.Value, MaxLoggedPath),
                context.Connection.RemoteIpAddress);
        if (request.Path.StartsWithSegments("/integrations/plc") && context.RequestServices.GetService<PlcRejections>() is { } rejections)
            await rejections.RecordAsync($"{request.Method} {request.Path}", StatusCodes.Status413PayloadTooLarge, null, null, TooLarge);
    }
}
