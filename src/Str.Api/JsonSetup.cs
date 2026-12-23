using System.Text.Json.Serialization;

namespace Str.Api;

/// <summary>
/// Cómo serializa STR hacia el dashboard: los enums como texto ("Closed", no 3). El dashboard compara esos textos, así
/// que las pruebas usan esta misma configuración en lugar de repetirla.
/// </summary>
public static class JsonSetup
{
    public static IServiceCollection AddStrJson(this IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        return services;
    }
}
