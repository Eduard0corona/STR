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
// administrador de servicios. La raíz queda en la carpeta de la API porque CreateBuilder la toma cuando el proceso
// arranca en system32, como un servicio. Fuera de un servicio de Windows no cambia nada.
builder.Host.UseWindowsService(o => o.ServiceName = "STR");

var connectionString = builder.Configuration.GetConnectionString("Str")
    ?? throw new InvalidOperationException("Falta ConnectionStrings:Str");

// «Str.Api admin …» (deploy/admin.sh): solo la base y los usuarios, sin levantar el servidor.
if (args is ["admin", ..])
{
    Environment.ExitCode = await AdminCommand.RunFromProgramAsync(args[1..], connectionString);
    return;
}

builder.AddStrServices(connectionString);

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
