using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using Str.Api;
using Str.Api.Hubs;
using Str.Api.Security;
using Str.Api.Status;
using Str.Api.Workers;
using Str.Application.Abstractions;
using Str.Application.Traceability;
using Str.Infrastructure;
using Str.Infrastructure.Persistence;
using Str.Integrations.Erp;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

var builder = WebApplication.CreateBuilder(args);
// En el servidor de pruebas de Windows STR corre como servicio (docs/instalacion-windows-pruebas.md): así responde al
// administrador de servicios y toma la carpeta de la API como raíz. Fuera de un servicio de Windows no cambia nada.
builder.Host.UseWindowsService(o => o.ServiceName = "STR");

var connectionString = builder.Configuration.GetConnectionString("Str")
    ?? throw new InvalidOperationException("Falta ConnectionStrings:Str");

// «Str.Api admin …» (deploy/admin.sh): solo la base y los usuarios, sin levantar el servidor.
if (args is ["admin", ..])
{
    Environment.ExitCode = await AdminCommand.RunFromProgramAsync(args[1..], connectionString);
    return;
}

var sizerSection = builder.Configuration.GetSection(SizerOptions.SectionName);
builder.Services.Configure<SizerOptions>(sizerSection);
var sizerBaseUrl = sizerSection["BaseUrl"];
if (string.IsNullOrWhiteSpace(sizerBaseUrl))
    throw new InvalidOperationException("Falta Sizer:BaseUrl");
var sizerBaseAddress = new Uri(sizerBaseUrl.EndsWith('/') ? sizerBaseUrl : sizerBaseUrl + "/");

var traceabilityOptions = builder.Configuration.GetSection(TraceabilityOptions.SectionName).Get<TraceabilityOptions>()
    ?? new TraceabilityOptions();
builder.Services.AddSingleton(traceabilityOptions);

builder.Services.AddStrJson();

builder.Services.AddInfrastructure(connectionString);
builder.Services.AddScoped<IRealtimeNotifier, SignalRNotifier>();
builder.Services.AddSingleton<HubSessions>();
builder.Services.AddSingleton<IErpPublisher, LoggingErpPublisher>();
builder.Services.AddScoped<TraceabilityService>();
builder.Services.AddStrAuth(builder.Configuration);

// Sizer
builder.Services.AddScoped<IInboxHandler, SizerInboxHandler>();
builder.Services.AddScoped<SizerEventsQuery>();
builder.Services.AddScoped<SystemStatus>();
builder.Services.AddScoped<DiagnosticReport>();
builder.Services.AddScoped<SizerEventIngestor>();
var sizerOptions = sizerSection.Get<SizerOptions>() ?? new SizerOptions();
if (sizerOptions.RecoveryBatchSize < SizerEventRecovery.MinBatchSize)
    throw new InvalidOperationException($"Sizer:RecoveryBatchSize tiene que ser de al menos {SizerEventRecovery.MinBatchSize}");
builder.Services.AddScoped(sp => new SizerEventRecovery(sp.GetRequiredService<ISizerEventGateway>(),
    sp.GetRequiredService<IInbox>(), sp.GetRequiredService<SizerEventIngestor>(), sizerOptions.RecoveryBatchSize));
builder.Services.AddSizerClients(sizerOptions, sizerBaseAddress, TimeProvider.System);
// Al apagar, los UnSubscribe van espaciados por la compuerta: el host tiene que esperarlos.
builder.Services.Configure<HostOptions>(o =>
{
    var needed = SizerSubscriptionWorker.UnsubscribeBudget(sizerOptions) + TimeSpan.FromSeconds(5);
    if (o.ShutdownTimeout < needed) o.ShutdownTimeout = needed;
});
builder.Services.AddHostedService<SizerSubscriptionWorker>();

// PLC (contrato provisional por HTTP, y el latido del contrato v1)
builder.Services.AddScoped<IInboxHandler, PlcInboxHandler>();
builder.Services.AddScoped<PlcEventIngestor>();
var plcSection = builder.Configuration.GetSection(PlcOptions.SectionName);
var plcOptions = plcSection.Get<PlcOptions>() ?? new PlcOptions();
if (plcOptions.HeartbeatTimeoutSeconds < 1)
    throw new InvalidOperationException("Plc:HeartbeatTimeoutSeconds tiene que ser de al menos 1 segundo");
// El PLC espera 5 s la validación de un bin (M5): la espera de STR tiene que dejar margen para la red.
if (plcOptions.DecisionWaitMilliseconds is < 0 or >= 5000)
    throw new InvalidOperationException("Plc:DecisionWaitMilliseconds tiene que estar entre 0 y 4999");
builder.Services.Configure<PlcOptions>(plcSection);
builder.Services.Configure<SimulatorOptions>(builder.Configuration.GetSection(SimulatorOptions.Section));
builder.Services.AddSingleton(plcOptions);
if (plcOptions.Stations.FirstOrDefault(s => !PlcIds.IsValid(s)) is { } badStation)
    throw new InvalidOperationException($"Plc:Stations: «{badStation}» no es un nombre de estación válido ({PlcIds.Rule})");
builder.Services.AddSingleton(sp => new PlcConnectionStatus(sp.GetRequiredService<TimeProvider>(), plcOptions.Stations));
builder.Services.AddSingleton(sp => new PlcRejections(
    sp.GetRequiredService<IRejectedRequestLog>(), sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<PlcRejections>>()));
builder.Services.AddScoped<PlcReception>();

// Respaldo: STR no lo hace (str-backup.timer), solo mira si el último está al día.
var backupOptions = builder.Configuration.GetSection(BackupOptions.SectionName).Get<BackupOptions>() ?? new BackupOptions();
backupOptions.Validate();
builder.Services.AddSingleton(backupOptions);
builder.Services.AddSingleton(new BackupMonitor(backupOptions));
builder.Services.AddSingleton(new CertificateMonitor(builder.Configuration[CertificateMonitor.PathKey]));

builder.Logging.AddStrLogFilters();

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

SecurityHeaders.Use(app);
HttpsForPeople.Use(app);
IntegrationLimits.Use(app);
DashboardFiles.Use(app);
app.UseStrAuth();
AuthEndpoints.Map(app);
app.MapStrEndpoints();

app.Run();
