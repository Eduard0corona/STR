using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Str.Api;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Infrastructure;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Persistence;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// Un host con solo los endpoints de /integrations y el que quita una estación del latido, para probarlos por HTTP. Todos sus parámetros tienen que estar
/// registrados: uno que falte se tomaría por el cuerpo del request y el host no arrancaría.
/// </summary>
public sealed class IntegrationEndpointsHost : IAsyncDisposable
{
    // La raíz de contenido es una carpeta vacía, para no leer el appsettings.json que trae la referencia a Str.Api.
    private readonly string _root = Directory.CreateTempSubdirectory("str-integrations-").FullName;
    private WebApplication _app = null!;

    public HttpClient Client { get; private set; } = null!;
    private ILoggerProvider? _logs;
    public IServiceProvider Services => _app.Services;

    /// <summary>Solo los endpoints, con la base en <paramref name="connectionString"/> y sin procesar el inbox.</summary>
    public static Task<IntegrationEndpointsHost> StartAsync(
        string connectionString, TimeProvider time, SizerConnectionStatus? sizer = null, PlcConnectionStatus? plc = null,
        PlcRejections? rejections = null, PlcOptions? plcOptions = null, string? sizerCallbackUrl = null,
        bool kestrel = false, ILoggerProvider? logs = null) =>
        new IntegrationEndpointsHost { _logs = logs }.StartAsync(kestrel, services =>
        {
            services
                .AddDbContext<StrDbContext>(o => o.UseNpgsql(connectionString))
                .AddScoped<IInbox>(sp => new EfInbox(sp.GetRequiredService<StrDbContext>()))
                .AddScoped<IStrDbContext>(sp => sp.GetRequiredService<StrDbContext>())
                .AddSingleton<IInboxSignal, InboxSignal>();
            AddEndpointServices(services, time, sizer, plc, rejections, plcOptions);
            // Como Program.cs (Configure<SizerOptions>): de aquí sale la clave del callback, si la lleva.
            if (sizerCallbackUrl is not null) services.Configure<SizerOptions>(o => o.CallbackUrl = sizerCallbackUrl);
        });

    /// <summary>
    /// Como la API: la infraestructura completa, con el InboxProcessor corriendo (si <paramref name="processInbox"/>) y
    /// los handlers reales del Sizer y del PLC, para probar la recepción v1 de punta a punta.
    /// </summary>
    public static Task<IntegrationEndpointsHost> StartWithInboxAsync(
        PostgresFixture pg, NotificationProbe probe, PlcRejections rejections, PlcOptions plcOptions, bool processInbox,
        string? connectionString = null) =>
        new IntegrationEndpointsHost().StartAsync(false, services =>
        {
            services.AddInfrastructure(connectionString ?? pg.ConnectionString);
            if (!processInbox) services.RemoveAll<IHostedService>();
            services
                .AddSingleton(probe)
                .AddScoped<IRealtimeNotifier, ProbeNotifier>()
                .AddSingleton(new OutboxScript())
                .AddScoped<IErpPublisher, ScriptedErpPublisher>()
                .AddSingleton<ISizerGateway>(new FakeSizerGateway())
                .AddSingleton(new TraceabilityOptions())
                .AddScoped<TraceabilityService>()
                .AddScoped<IInboxHandler, SizerInboxHandler>()
                .AddScoped<IInboxHandler, PlcInboxHandler>();
            AddEndpointServices(services, TimeProvider.System, null, null, rejections, plcOptions);
        });

    private static void AddEndpointServices(
        IServiceCollection services, TimeProvider time, SizerConnectionStatus? sizer, PlcConnectionStatus? plc,
        PlcRejections? rejections, PlcOptions? plcOptions)
    {
        services
            .AddScoped<SizerEventIngestor>()
            .AddScoped<PlcEventIngestor>()
            .AddScoped<PlcReception>()
            .AddSingleton(sizer ?? new SizerConnectionStatus(time))
            .AddSingleton(plc ?? new PlcConnectionStatus(time))
            .AddSingleton(rejections ?? InMemoryRejectedRequestLog.Plc(time))
            .AddSingleton(plcOptions ?? new PlcOptions());
        services.RemoveAll<TimeProvider>();
        services.AddSingleton(time);
    }

    /// <param name="kestrel">Kestrel en un puerto local en lugar de TestServer: para lo que solo hace Kestrel, como cortar
    /// un cuerpo por partes que pasa del tope.</param>
    private async Task<IntegrationEndpointsHost> StartAsync(bool kestrel, Action<IServiceCollection> configure)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            ContentRootPath = _root,
        });
        if (kestrel) builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        else builder.WebHost.UseTestServer();
        // Como en Development (dotnet run): en Production ASP.NET Core no revisa que un singleton no tome un servicio
        // scoped. Valida lo que registra este host; la composición completa de Program.cs la valida StrCompositionTests.
        builder.Host.UseDefaultServiceProvider(o => { o.ValidateScopes = true; o.ValidateOnBuild = true; });
        // Como appsettings.json, que esta raíz vacía no lee: cada SQL en la consola haría lentas las pruebas de carga.
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
        // Los mismos filtros que Program.cs, para que una prueba que lee el log vea lo que se escribe en planta.
        builder.Logging.AddStrLogFilters();
        if (_logs is not null) builder.Logging.AddProvider(_logs);
        configure(builder.Services);
        _app = builder.Build();
        IntegrationLimits.Use(_app);
        Endpoints.MapIntegrations(_app);
        Endpoints.MapPlcStations(_app);
        await _app.StartAsync();
        Client = kestrel
            ? new HttpClient
            {
                BaseAddress = new Uri(_app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                    .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First()),
            }
            : _app.GetTestClient();
        return this;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }
}
