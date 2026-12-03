using System.Text.Json.Serialization;
using Str.Api;
using Str.Api.Hubs;
using Str.Api.Workers;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Infrastructure;
using Str.Infrastructure.Persistence;
using Str.Integrations.Erp;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Str")
    ?? throw new InvalidOperationException("Falta ConnectionStrings:Str");

var sizerSection = builder.Configuration.GetSection(SizerOptions.SectionName);
builder.Services.Configure<SizerOptions>(sizerSection);
var sizerBaseUrl = sizerSection["BaseUrl"];
if (string.IsNullOrWhiteSpace(sizerBaseUrl))
    throw new InvalidOperationException("Falta Sizer:BaseUrl");
var sizerBaseAddress = new Uri(sizerBaseUrl.EndsWith('/') ? sizerBaseUrl : sizerBaseUrl + "/");

var traceabilityOptions = builder.Configuration.GetSection(TraceabilityOptions.SectionName).Get<TraceabilityOptions>()
    ?? new TraceabilityOptions();
builder.Services.AddSingleton(traceabilityOptions);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddInfrastructure(connectionString);
builder.Services.AddScoped<IRealtimeNotifier, SignalRNotifier>();
builder.Services.AddSingleton<IErpPublisher, LoggingErpPublisher>();
builder.Services.AddScoped<TraceabilityService>();

// Sizer
builder.Services.AddScoped<IInboxHandler, SizerInboxHandler>();
builder.Services.AddScoped<SizerEventIngestor>();
builder.Services.AddScoped<SizerEventRecovery>();
// Una sola compuerta para SizerService y SizerEventService. Falla al arrancar si la pausa configurada baja de 5 s.
var sizerOptions = sizerSection.Get<SizerOptions>() ?? new SizerOptions();
builder.Services.AddSingleton(SizerCallGate.FromOptions(sizerOptions, TimeProvider.System));
// Al apagar, los UnSubscribe van espaciados por la compuerta: el host tiene que esperarlos.
builder.Services.Configure<HostOptions>(o =>
{
    var needed = SizerSubscriptionWorker.UnsubscribeBudget(sizerOptions) + TimeSpan.FromSeconds(5);
    if (o.ShutdownTimeout < needed) o.ShutdownTimeout = needed;
});
builder.Services.AddHttpClient<ISizerGateway, SizerHttpGateway>(c =>
{
    c.BaseAddress = sizerBaseAddress;
    c.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<ISizerEventGateway, SizerHttpEventGateway>(c =>
{
    c.BaseAddress = sizerBaseAddress;
    c.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHostedService<SizerSubscriptionWorker>();

// PLC (contrato provisional por HTTP)
builder.Services.AddScoped<IInboxHandler, PlcInboxHandler>();
builder.Services.AddScoped<PlcEventIngestor>();

var app = builder.Build();

// En desarrollo aplica las migraciones; en planta solo comprueba que estén aplicadas (ver DatabaseStartup).
await using (var scope = app.Services.CreateAsyncScope())
{
    await DatabaseStartup.PrepareAsync(
        scope.ServiceProvider.GetRequiredService<StrDbContext>(),
        app.Environment.IsDevelopment(),
        app.Logger,
        app.Lifetime.ApplicationStopping);
}

app.MapStrEndpoints();
app.MapHub<MonitorHub>("/hubs/monitor");

app.Run();
