using Microsoft.Extensions.DependencyInjection;
using Str.Application.Abstractions;

namespace Str.Integrations.Sizer;

public static class DependencyInjection
{
    /// <summary>
    /// Registra los dos clientes del Sizer con una sola <see cref="SizerCallGate"/>. Tiene que ser la misma instancia
    /// para los dos, porque son el mismo Sizer: con una por cliente, una llamada de SizerService y otra de
    /// SizerEventService podrían salir juntas o a menos de 5 s. Falla si la pausa configurada baja de 5 s.
    /// </summary>
    public static IServiceCollection AddSizerClients(
        this IServiceCollection services, SizerOptions options, Uri baseAddress, TimeProvider time)
    {
        services.AddSingleton(SizerCallGate.FromOptions(options, time));
        services.AddHttpClient<ISizerGateway, SizerHttpGateway>(c =>
        {
            c.BaseAddress = baseAddress;
            c.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddHttpClient<ISizerEventGateway, SizerHttpEventGateway>(c =>
        {
            c.BaseAddress = baseAddress;
            c.Timeout = TimeSpan.FromSeconds(15);
        });
        return services;
    }
}
