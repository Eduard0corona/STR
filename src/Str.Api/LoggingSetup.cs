namespace Str.Api;

/// <summary>Los filtros de log de STR. Los usa Program.cs y las pruebas, que así revisan lo mismo que corre en planta.</summary>
public static class LoggingSetup
{
    /// <summary>
    /// El log de cada request de ASP.NET Core lleva la ruta, y la del callback del Sizer lleva su clave (ADR 0025): ese
    /// log queda solo con advertencias. En código, después de la configuración, para que appsettings no lo vuelva a
    /// encender sin querer.
    /// </summary>
    public static ILoggingBuilder AddStrLogFilters(this ILoggingBuilder logging) =>
        logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
}
