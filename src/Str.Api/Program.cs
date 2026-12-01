using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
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

if (app.Environment.IsDevelopment())
{
    // En desarrollo la base se pone al día al arrancar. En planta no: las migraciones se aplican antes de desplegar,
    // con el script o el bundle del README, para que el cambio de esquema sea un paso visible y con respaldo.
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<StrDbContext>().Database.MigrateAsync();
}

app.MapStrEndpoints();
app.MapHub<MonitorHub>("/hubs/monitor");

app.Run();
