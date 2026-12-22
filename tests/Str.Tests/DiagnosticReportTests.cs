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
using Str.Domain.Traceability;
using Str.Infrastructure.Messaging;
using Str.Infrastructure.Monitoring;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Queries;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// El texto que el técnico copia para soporte. Tiene que llegar completo aunque la base no responda, y no puede llevar
/// secretos: se pega en un correo o en un chat.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class DiagnosticReportTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);
    private const string Secret = "secreto-de-prueba";

    private readonly FakeTimeProvider _time = new(T0);

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private sealed class Env : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "Str.Api";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private async Task<string> Report(
        StrDbContext db, SizerConnectionStatus sizer, PlcConnectionStatus? plc = null, PlcRejections? rejections = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Str"] = $"Host=db;Port=5432;Database=str;Username=str;Password={Secret}",
        }).Build();
        var options = Options.Create(new SizerOptions
        {
            BaseUrl = "http://172.16.50.177:8001/",
            CallbackUrl = $"http://usuario:{Secret}@172.16.50.130:5080/integrations/sizer/events",
            SubscribeOnStartup = true,
            Events = ["PackComplete"],
        });
        await using var services = new ServiceCollection().BuildServiceProvider();
        var queries = new StatusQueries(db);
        var status = new SystemStatus(
            queries,
            sizer,
            plc ?? new PlcConnectionStatus(_time),
            rejections ?? new PlcRejections(pg.RejectedRequestLog(), _time),
            new BackupMonitor(new BackupOptions()),
            new BackupOptions(),
            new CertificateMonitor(null),
            new ServiceRunRecorder(
                services.GetRequiredService<IServiceScopeFactory>(), _time, NullLogger<ServiceRunRecorder>.Instance),
            options,
            Options.Create(new PlcOptions()),
            new TraceabilityOptions(),
            config,
            new Env(),
            _time,
            NullLogger<SystemStatus>.Instance);
        return await new DiagnosticReport(status, queries, new TraceabilityQueries(db), sizer, NullLogger<DiagnosticReport>.Instance)
            .BuildAsync(Ct);
    }

    [Fact]
    public async Task The_report_has_every_section_and_no_secrets()
    {
        await using (var db = pg.CreateContext())
        {
            var inbox = new EfInbox(db);
            await inbox.TryStartRecoveryCursorAsync("sizer", "PackComplete", 10, Ct);
            await inbox.TryAddAsync("sizer", "PackComplete:a:11", "PackComplete", "{}", 11, Ct);
            // El Sizer reinició su numeración: el último recibido es el 3, aunque el 11 sea mayor.
            await inbox.TryAddAsync("sizer", "PackComplete:b:3", "PackComplete", "{}", 3, Ct);
            db.UnlinkedWeights.Add(UnlinkedWeight.Record(
                "recepcion-1", 401.2m, T0, "v1:recepcion-1:W-1", "R-9", UnlinkedWeight.ReadingNotYetReceived));
            db.Inbox.Add(new InboxMessage
            {
                Source = "sizer", MessageKey = "BatchChange:12:b", EventType = "BatchChange", Payload = "{}",
                SourceSequence = 12, ReceivedAt = T0, Attempts = 3,
                LastError = "línea 1\nlínea 2 " + new string('x', DiagnosticReport.ErrorLength) + "FIN",
            });
            await db.SaveChangesAsync(Ct);
        }
        var sizer = new SizerConnectionStatus(_time);
        sizer.CallSucceeded("Subscribe");
        sizer.Subscribed("PackComplete", accepted: true);
        sizer.CallbackReceived();
        var plc = new PlcConnectionStatus(_time);
        plc.HeartbeatReceived("recepcion-1");
        var rejections = new PlcRejections(pg.RejectedRequestLog(), _time);
        await rejections.RecordAsync(PlcReception.ReadsEndpoint, 400, "recepcion-1", "R-1", "Falta occurredAt.");

        await using var read = pg.CreateContext();
        var text = await Report(read, sizer, plc, rejections);

        Assert.Contains("Diagnóstico de STR", text);
        Assert.Contains("- Base de datos: bien.", text);
        // El evento que sigue reintentando pone al Sizer en atención.
        Assert.Contains("- Sizer: atención. 1 eventos del Sizer están reintentando.", text);
        Assert.Contains("Suscripciones: PackComplete aceptada", text);
        Assert.Contains("- PLC: bien. Con comunicación: último latido hace 0 s.", text);
        Assert.Contains("- recepcion-1: 2026-12-10 08:00:00 UTC.", text);
        Assert.Contains("- 2026-12-10 08:00:00 UTC 400 POST /integrations/plc/v1/reception/reads, estación recepcion-1, id R-1: Falta occurredAt.", text);
        Assert.Contains("1 en total.", text);
        Assert.Contains("- recepcion-1, 401.200 kg, pesado 2026-12-10 08:00:00 UTC, lectura R-9: Su lectura todavía no llega.", text);
        Assert.Contains("- PackComplete: cursor 10", text);
        Assert.Contains("último recibido 3.", text);
        // El error queda en una línea y cortado: el texto tiene que caber en un mensaje.
        // «línea 1 línea 2 » son 16 caracteres: el resto, hasta ErrorLength, son x, y luego el corte.
        Assert.Contains("sizer BatchChange 12, recibido 2026-12-10 08:00:00 UTC, 3 intentos: línea 1 línea 2 "
            + new string('x', DiagnosticReport.ErrorLength - 16) + "…" + Environment.NewLine, text);
        Assert.DoesNotContain("FIN", text);
        Assert.DoesNotContain("sizer PackComplete 11", text);
        Assert.Contains("Sin huecos registrados.", text);
        Assert.Contains("Configuración", text);
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain("usuario", text);
    }

    [Fact]
    public async Task Only_unprocessed_events_with_failed_attempts_count_and_the_newest_come_first()
    {
        await using (var db = pg.CreateContext())
        {
            for (var i = 1; i <= DiagnosticReport.FailedLimit + 1; i++)
                db.Inbox.Add(Message($"falla-{i}", i, attempts: 1));
            // Falló y luego se procesó: no hay nada que buscar.
            db.Inbox.Add(Message("procesado", 100, attempts: 3, processedAt: T0));
            // Todavía no se intenta: está en cola, no fallando.
            db.Inbox.Add(Message("en-cola", 200, attempts: 0));
            await db.SaveChangesAsync(Ct);
            // El Sizer reinició su numeración: el fallido más reciente trae un consecutivo bajo y va primero.
            db.Inbox.Add(Message("falla-tras-reinicio", 1, attempts: 1));
            await db.SaveChangesAsync(Ct);
        }

        await using var read = pg.CreateContext();
        var failed = await new StatusQueries(read).FailedAsync(DiagnosticReport.FailedLimit, Ct);

        Assert.Equal(
            new long?[] { 1, 11, 10, 9, 8, 7, 6, 5, 4, 3 },
            failed.Select(m => m.Sequence));
    }

    private static InboxMessage Message(string key, long sequence, int attempts, DateTimeOffset? processedAt = null) => new()
    {
        Source = "sizer", MessageKey = key, EventType = "PackComplete", Payload = "{}", SourceSequence = sequence,
        ReceivedAt = T0, Attempts = attempts, LastError = attempts > 0 ? "falló" : null, ProcessedAt = processedAt,
    };

    [Fact]
    public async Task Without_the_database_the_report_still_arrives_and_says_what_it_could_not_read()
    {
        // Nadie escucha en el puerto 1: la conexión se rechaza de inmediato.
        var options = new DbContextOptionsBuilder<StrDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str;Timeout=2").Options;
        await using var db = new StrDbContext(options);
        var sizer = new SizerConnectionStatus(_time);
        sizer.CallFailed("Subscribe", new HttpRequestException("Connection refused"));

        var text = await Report(db, sizer);

        Assert.Contains("- Base de datos: falla.", text);
        Assert.Contains("Última falla: Subscribe 2026-12-10 08:00:00 UTC, falló: Connection refused", text);
        // Los rechazos del PLC, la recuperación, los eventos sin procesar, los pesos sin lectura, las decisiones del panel sin
        // lectura y con motivo, las lecturas del CSV y los huecos salen de la base.
        Assert.Equal(8, text.Split("No se pudo consultar: la base no responde.").Length - 1);
        Assert.Contains("Requests del PLC rechazados (los 10 más recientes)" + Environment.NewLine +
            "No se pudo consultar: la base no responde.", text);
        Assert.Contains("Configuración", text);
    }
}
