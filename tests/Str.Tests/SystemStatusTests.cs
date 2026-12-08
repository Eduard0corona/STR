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

    [Fact]
    public async Task Without_the_database_the_downtime_is_unknown_not_empty()
    {
        // Nadie escucha en el puerto 1: la conexión se rechaza de inmediato.
        var options = new DbContextOptionsBuilder<StrDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2").Options;
        await using var db = new StrDbContext(options);
        var time = new FakeTimeProvider(T0);
        await using var services = new ServiceCollection().BuildServiceProvider();
        var status = new SystemStatus(
            new StatusQueries(db),
            new SizerConnectionStatus(time),
            new ServiceRunRecorder(
                services.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<ServiceRunRecorder>.Instance),
            Options.Create(new SizerOptions()),
            new TraceabilityOptions(),
            new ConfigurationBuilder().Build(),
            new Env(),
            time,
            NullLogger<SystemStatus>.Instance);

        var response = await status.BuildAsync(CancellationToken.None);

        // Una lista vacía diría «sin huecos registrados»: el técnico creería que no faltan lecturas de ningún periodo.
        Assert.Null(response.Downtime);
        Assert.Equal(HealthState.Bad, response.Components.Single(c => c.Key == "database").State);
        Assert.All(response.Components.Where(c => c.Key is "sizer" or "plc" or "erp"),
            c => Assert.Equal(HealthState.Off, c.State));
    }
}
