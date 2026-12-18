using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Str.Api.Status;
using Str.Application.Traceability;
using Str.Infrastructure.Monitoring;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Queries;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// GET /api/status tiene que responder justo cuando la base falla, y sin afirmar lo que no pudo leer.
/// </summary>
public sealed class SystemStatusTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);

    private sealed class Env : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "Str.Api";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    internal static async Task<StatusResponse> Build(
        StrDbContext db, SizerOptions sizer, PlcConnectionStatus? plc = null, FakeTimeProvider? clock = null,
        PlcRejections? rejections = null, BackupOptions? backup = null, string? certificatePath = null)
    {
        var time = clock ?? new FakeTimeProvider(T0);
        await using var services = new ServiceCollection().BuildServiceProvider();
        var status = new SystemStatus(
            new StatusQueries(db),
            new SizerConnectionStatus(time),
            plc ?? new PlcConnectionStatus(time),
            rejections ?? InMemoryRejectedRequestLog.Plc(time),
            new BackupMonitor(backup ?? new BackupOptions()),
            backup ?? new BackupOptions(),
            new CertificateMonitor(certificatePath),
            new ServiceRunRecorder(
                services.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<ServiceRunRecorder>.Instance),
            Options.Create(sizer),
            Options.Create(new PlcOptions()),
            new TraceabilityOptions(),
            new ConfigurationBuilder().Build(),
            new Env(),
            time,
            NullLogger<SystemStatus>.Instance);
        return await status.BuildAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Without_the_database_the_certificate_card_still_shows()
    {
        var options = new DbContextOptionsBuilder<StrDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2").Options;
        await using var db = new StrDbContext(options);

        // Con HTTPS configurado pero el archivo ausente: el aviso tiene que verse aunque la base no responda.
        var response = await Build(db, new SizerOptions(), certificatePath: "/no/existe/str.crt");

        var certificate = response.Components.Single(c => c.Key == "certificate");
        Assert.Equal(HealthState.Bad, certificate.State);
        Assert.Contains("/no/existe/str.crt", certificate.Message);
    }

    [Fact]
    public async Task Without_the_database_the_downtime_is_unknown_not_empty()
    {
        // Nadie escucha en el puerto 1: la conexión se rechaza de inmediato.
        var options = new DbContextOptionsBuilder<StrDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2").Options;
        await using var db = new StrDbContext(options);

        var response = await Build(db, new SizerOptions());

        // Una lista vacía diría «sin huecos registrados»: el técnico creería que no faltan lecturas de ningún periodo.
        Assert.Null(response.Downtime);
        // Lo mismo con los rechazos del PLC: «Ninguno» diría que el PLC no ha mandado nada mal formado.
        Assert.Null(response.PlcRejections);
        Assert.Equal(HealthState.Bad, response.Components.Single(c => c.Key == "database").State);
        Assert.All(response.Components.Where(c => c.Key is "sizer" or "plc" or "erp"),
            c => Assert.Equal(HealthState.Off, c.State));
    }

    [Fact]
    public async Task Without_the_database_a_silent_plc_station_still_turns_the_plc_red()
    {
        // La red de planta se cae y con ella la base y el PLC: el aviso del latido no puede desaparecer.
        var options = new DbContextOptionsBuilder<StrDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2").Options;
        await using var db = new StrDbContext(options);
        var time = new FakeTimeProvider(T0);
        var plc = new PlcConnectionStatus(time);
        plc.HeartbeatReceived("recepcion-1");
        time.Advance(TimeSpan.FromMinutes(5));

        var response = await Build(db, new SizerOptions(), plc, time);

        var health = response.Components.Single(c => c.Key == "plc");
        Assert.Equal(HealthState.Bad, health.State);
        Assert.Contains("No llega el latido del PLC (recepcion-1)", health.Message);
        Assert.Equal([new PlcHeartbeat("recepcion-1", T0)], response.PlcHeartbeats);
    }

    [Fact]
    public async Task A_station_removed_from_the_dashboard_no_longer_turns_the_plc_red()
    {
        var options = new DbContextOptionsBuilder<StrDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2").Options;
        await using var db = new StrDbContext(options);
        var time = new FakeTimeProvider(T0);
        var plc = new PlcConnectionStatus(time);
        plc.HeartbeatReceived("prueba-mecatronico");
        plc.HeartbeatReceived("recepcion-1");
        time.Advance(TimeSpan.FromMinutes(5));
        plc.HeartbeatReceived("recepcion-1");

        Assert.True(plc.Forget("prueba-mecatronico"));
        var response = await Build(db, new SizerOptions(), plc, time);

        // Queda la estación que sí manda latido: con comunicación, aunque la base no responda.
        var health = response.Components.Single(c => c.Key == "plc");
        Assert.Equal(HealthState.Ok, health.State);
        Assert.DoesNotContain("prueba-mecatronico", health.Message);
        Assert.Equal([new PlcHeartbeat("recepcion-1", T0.AddMinutes(5))], response.PlcHeartbeats);
    }
}

[Collection(PostgresCollection.Name)]
public sealed class SystemStatusWithDatabaseTests(PostgresFixture pg) : IAsyncLifetime
{
    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task A_callback_on_localhost_with_the_sizer_on_another_machine_turns_the_sizer_red()
    {
        // La configuración por defecto del repositorio, con el Sizer de la red de planta.
        await using var db = pg.CreateContext();

        var response = await SystemStatusTests.Build(db, new SizerOptions
        {
            BaseUrl = "http://172.16.50.177:8001/",
            CallbackUrl = "http://localhost:5080/integrations/sizer/events",
            SubscribeOnStartup = true,
            Events = ["PackComplete"],
        });

        var sizer = response.Components.Single(c => c.Key == "sizer");
        Assert.Equal(HealthState.Bad, sizer.State);
        Assert.Contains("Sizer:CallbackUrl", sizer.Message);
    }
}
