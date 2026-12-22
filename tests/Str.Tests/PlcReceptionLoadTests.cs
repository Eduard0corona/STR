using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Str.Domain.Traceability;
using Str.Infrastructure.Messaging;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;
using Xunit.Abstractions;

namespace Str.Tests;

/// <summary>
/// La recepción v1 con varias estaciones y requests simultáneos, por HTTP y con el InboxProcessor real. El PLC detiene
/// el bin y le da 5 s a STR: estas pruebas cuidan que la decisión llegue en el mismo request con la carga de planta, que
/// un reenvío simultáneo no duplique el bin y que una ráfaga no deje a STR sin conexiones a la base. Los números están en
/// docs/pruebas/2026-12-14-carga-plc-v1.md, y se vuelven a medir con <see cref="PlcReceptionLoadMeasurements"/>.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PlcReceptionConcurrencyTests(PostgresFixture pg) : IAsyncLifetime
{
    private readonly PlcLoad _load = new(pg);

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => _load.DisposeAsync().AsTask();

    [Fact]
    public async Task Stations_sending_one_read_at_a_time_get_the_decision_in_the_same_request()
    {
        // Lo que hará cada estación: una lectura, y la siguiente hasta tener la respuesta, porque el bin está detenido.
        var client = await _load.Start(_load.PlantConnection());

        var samples = await PlcLoad.Stations(client, stations: 4, perStation: 10);

        Assert.All(samples, s => Assert.Equal((200, s.Expected), (s.Status, s.Decision)));
        Assert.Equal(40, await _load.Bins());
    }

    [Fact]
    public async Task Reads_and_their_resends_at_the_same_time_create_one_bin_each()
    {
        // El PLC reenvía desde su CSV lo que no tuvo respuesta; el original puede seguir en camino.
        var client = await _load.Start(_load.PlantConnection());

        var samples = await Task.WhenAll(Enumerable.Range(1, 50).SelectMany(i => new[]
        {
            PlcLoad.Send(client, PlcLoad.StationOf(i), $"R-{i}", i),
            PlcLoad.Send(client, PlcLoad.StationOf(i), $"R-{i}", i, resent: true),
        }));

        Assert.All(samples, s => Assert.Contains(s.Status, new[] { 200, 202 }));
        Assert.All(samples.Where(s => s.Status == 200), s => Assert.Equal(s.Expected, s.Decision));
        await PlcLoad.WaitUntil(async () => await _load.Bins() == 50);
        await using var db = pg.CreateContext();
        Assert.Equal(50, await db.Inbox.CountAsync(m => m.EventType == PlcV1EventTypes.ReceptionRead));
        // Un reenvío que llega después de su lectura deja un registro del CSV; uno que llega antes es la lectura misma.
        Assert.InRange(await db.Inbox.CountAsync(m => m.EventType == PlcV1EventTypes.ReceptionReadFromCsv), 0, 50);
        Assert.Equal(50, await db.InboundBins.Select(b => new { b.Station, b.RequestId }).Distinct().CountAsync());
        Assert.Empty(await _load.Rejections.RecentAsync(50, default));
    }

    [Fact]
    public async Task With_a_normal_role_and_the_plant_pool_a_burst_gets_no_503()
    {
        // En planta STR entra con un rol sin SUPERUSER (docs/despliegue.md), y PostgreSQL le deja max_connections menos
        // las reservadas: 97 de 100. El pool de Npgsql por omisión abre hasta 100, así que en una ráfaga PostgreSQL
        // rechazaba conexiones: el PLC recibía 503 y el InboxProcessor se detenía. El pool de str.env.example lo evita.
        var pool = PlcLoad.PlantPoolSize();
        Assert.InRange(pool, 1, 50);
        var client = await _load.Start(_load.NormalRole(pool));

        var samples = await Task.WhenAll(Enumerable.Range(1, 200)
            .Select(i => PlcLoad.Send(client, PlcLoad.StationOf(i), $"R-{i}", i)));

        Assert.DoesNotContain(samples, s => s.Status >= 500);
        await PlcLoad.WaitUntil(async () => await _load.Bins() == 200);
    }
}

/// <summary>
/// Mide la recepción v1 con más carga de la que cabe en la suite: varias estaciones, ráfagas, eventos del Sizer
/// acumulados y un mensaje que falla. No afirma tiempos, porque dependen de la máquina: los escribe en la salida de la
/// prueba. Corre solo con STR_MEDIR_CARGA=1; cómo se corre y qué salió está en docs/pruebas/2026-12-14-carga-plc-v1.md.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PlcReceptionLoadMeasurements(PostgresFixture pg, ITestOutputHelper output) : IAsyncLifetime
{
    private readonly PlcLoad _load = new(pg);

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => _load.DisposeAsync().AsTask();

    [MeasurementTheory]
    [InlineData(1, 50)]
    [InlineData(4, 25)]
    [InlineData(8, 25)]
    public async Task Stations_sending_one_read_at_a_time(int stations, int perStation)
    {
        var client = await _load.Start(_load.PlantConnection());
        var sw = Stopwatch.StartNew();
        var samples = await PlcLoad.Stations(client, stations, perStation);
        Report($"{stations} estaciones × {perStation} lecturas, de una en una", samples, sw.Elapsed);
    }

    // pool 0: el de str.env.example. 100 es el de Npgsql por omisión, el que había antes.
    [MeasurementTheory]
    [InlineData(100, 0)]
    [InlineData(200, 0)]
    [InlineData(400, 0)]
    [InlineData(800, 0)]
    [InlineData(200, 100)]
    public async Task A_burst_of_reads_in_parallel(int count, int pool)
    {
        pool = pool == 0 ? PlcLoad.PlantPoolSize() : pool;
        var client = await _load.Start(_load.NormalRole(pool));
        var sw = Stopwatch.StartNew();
        var samples = await Task.WhenAll(Enumerable.Range(1, count)
            .Select(i => PlcLoad.Send(client, PlcLoad.StationOf(i), $"R-{i}", i)));
        Report($"ráfaga de {count} en paralelo, pool {pool}", samples, sw.Elapsed);
        // Lo que contestó 503 no siempre alcanzó a entrar al inbox: el PLC lo reenvía.
        await PlcLoad.WaitUntil(async () => await PendingInbox() == 0, seconds: 120);
        output.WriteLine($"  inbox vacío a los {sw.Elapsed.TotalMilliseconds:F0} ms, {await _load.Bins()} bins");
    }

    [MeasurementTheory]
    [InlineData(500)]
    [InlineData(2000)]
    public async Task A_read_behind_a_backlog_of_sizer_events(int packs)
    {
        // Lo que pasa al volver de una caída: la recuperación mete al inbox los eventos que el Sizer generó mientras
        // tanto, y el inbox se procesa en orden de llegada.
        await AddSizerPacks(packs);
        var client = await _load.Start(_load.PlantConnection());
        var sw = Stopwatch.StartNew();
        var read = await PlcLoad.Send(client, "recepcion-1", "R-1", 1);
        output.WriteLine($"{packs} PackComplete en cola: la lectura contestó {read.Status} {read.Decision} en {read.Ms:F0} ms");
        await PlcLoad.WaitUntil(async () => await PendingInbox() == 0, seconds: 120);
        output.WriteLine($"  inbox vacío a los {sw.Elapsed.TotalMilliseconds:F0} ms, {await Failed()} mensajes con fallas");
    }

    [MeasurementFact]
    public async Task A_read_behind_a_message_that_fails()
    {
        // Un mensaje sin handler falla en cada intento. El InboxProcessor lo reintenta antes de seguir con los demás.
        await using (var db = pg.CreateContext())
            await new EfInbox(db).TryAddAsync("sin-handler", "x", "Prueba", "{}", null, CancellationToken.None);
        var client = await _load.Start(_load.PlantConnection());
        var sw = Stopwatch.StartNew();
        var read = await PlcLoad.Send(client, "recepcion-1", "R-1", 1);
        output.WriteLine($"detrás de un mensaje que falla: la lectura contestó {read.Status} {read.Decision} en {read.Ms:F0} ms");
        await PlcLoad.WaitUntil(async () => await _load.Bins() == 1, seconds: 120);
        output.WriteLine($"  decidida a los {sw.Elapsed.TotalMilliseconds:F0} ms");
    }

    private void Report(string name, IReadOnlyCollection<PlcLoad.Sample> samples, TimeSpan total)
    {
        var ms = samples.Select(s => s.Ms).Order().ToArray();
        double P(double q) => ms[Math.Min(ms.Length - 1, (int)Math.Ceiling(q * ms.Length) - 1)];
        var answers = string.Join(", ", samples.GroupBy(s => s.Status).OrderBy(g => g.Key)
            .Select(g => $"{g.Key}: {g.Count()}"));
        output.WriteLine($"{name}: {samples.Count} lecturas en {total.TotalMilliseconds:F0} ms; " +
            $"p50 {P(0.5):F0} ms, p95 {P(0.95):F0} ms, máx {ms[^1]:F0} ms; {answers}");
    }

    private async Task AddSizerPacks(int count)
    {
        await using var db = pg.CreateContext();
        var inbox = new EfInbox(db);
        var guid = Guid.NewGuid().ToString();
        for (var id = 1; id <= count; id++)
        {
            var e = new SizerEvent(id, "PackComplete", null, new Dictionary<string, string>
            {
                ["BatchGuid"] = guid, ["PackId"] = $"{id}", ["BatchId"] = "7", ["OutletId"] = $"{id % 12 + 1}",
                ["PackCount"] = "120", ["PackWeightDecigrams"] = "180000", ["BatchIds"] = "7,8",
                ["BatchNames"] = "L-1,L-2", ["FruitCounts"] = "100,20", ["FruitWeightsDecigrams"] = "150000,30000",
            });
            await inbox.TryAddAsync(SizerEventIngestor.Source, $"PackComplete:{guid}:{id}", "PackComplete",
                SizerEventParser.Serialize(e), id, CancellationToken.None);
        }
    }

    private async Task<int> PendingInbox()
    {
        await using var db = pg.CreateContext();
        return await db.Inbox.CountAsync(m => m.ProcessedAt == null && m.Attempts < 10);
    }

    private async Task<int> Failed()
    {
        await using var db = pg.CreateContext();
        return await db.Inbox.CountAsync(m => m.Attempts > 0);
    }
}

/// <summary>Lo que comparten las pruebas de carga: el host con el InboxProcessor, el rol de planta y los requests.</summary>
public sealed class PlcLoad(PostgresFixture pg) : IAsyncDisposable
{
    private const string Reads = "/integrations/plc/v1/reception/reads";
    private const string RegisteredLot = "L-1";
    private static readonly DateTimeOffset FirstRead = new(2026, 12, 11, 8, 0, 0, TimeSpan.FromHours(-7));

    private IntegrationEndpointsHost? _host;

    public PlcRejections Rejections { get; } = InMemoryRejectedRequestLog.Plc(TimeProvider.System);

    /// <summary>Una respuesta: el código, la decisión (o el estado, o el error), la que debía ser y lo que tardó.</summary>
    public sealed record Sample(int Status, string? Decision, string Expected, double Ms);

    /// <summary>Registra el lote de prueba y levanta el host como la API, con la espera de 3 s por omisión.</summary>
    public async Task<HttpClient> Start(string? connectionString = null)
    {
        await using (var db = pg.CreateContext())
        {
            db.Lots.Add(new Lot(RegisteredLot, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        _host = await IntegrationEndpointsHost.StartWithInboxAsync(
            pg, new NotificationProbe(), Rejections, new PlcOptions(), processInbox: true, connectionString);
        return _host.Client;
    }

    /// <summary>
    /// La conexión como en planta: un rol sin SUPERUSER, con el pool indicado. Vacía antes los pools del proceso, porque
    /// las conexiones que otras pruebas dejaron abiertas ocupan lugares que en planta no estarían ocupados.
    /// </summary>
    public string NormalRole(int pool)
    {
        using (var db = pg.CreateContext())
            db.Database.ExecuteSqlRaw("""
                DO $$ BEGIN
                  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'str_planta') THEN
                    CREATE ROLE str_planta LOGIN PASSWORD 'str_planta';
                  END IF;
                END $$;
                GRANT ALL ON ALL TABLES IN SCHEMA public TO str_planta;
                GRANT ALL ON ALL SEQUENCES IN SCHEMA public TO str_planta;
                """);
        NpgsqlConnection.ClearAllPools();
        return new NpgsqlConnectionStringBuilder(pg.ConnectionString)
        {
            Username = "str_planta", Password = "str_planta", MaxPoolSize = pool,
        }.ConnectionString;
    }

    /// <summary>
    /// La conexión de planta: el rol sin SUPERUSER y el pool de str.env.example. Las pruebas con muchos requests a la vez
    /// la usan siempre: con el pool por omisión (100) y el PostgreSQL de la prueba (100 conexiones), una ráfaga puede
    /// pasar del límite según lo que hayan dejado abierto otras pruebas, y PostgreSQL contesta «too many clients».
    /// </summary>
    public string PlantConnection() => NormalRole(PlantPoolSize());

    /// <summary>El Maximum Pool Size de la conexión en deploy/str.env.example, la configuración que se copia a planta.</summary>
    public static int PlantPoolSize()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Str.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var line = File.ReadLines(Path.Combine(dir.FullName, "deploy", "str.env.example"))
            .Single(l => l.StartsWith("ConnectionStrings__Str=", StringComparison.Ordinal));
        var match = Regex.Match(line, @"Maximum Pool Size=(\d+)", RegexOptions.IgnoreCase);
        Assert.True(match.Success, "La conexión de str.env.example no fija Maximum Pool Size.");
        return int.Parse(match.Groups[1].Value);
    }

    public static string StationOf(int n) => $"recepcion-{n % 2 + 1}";

    /// <summary>Una lectura. Una de cada cinco es de un lote no registrado y queda en revisión.</summary>
    public static async Task<Sample> Send(HttpClient client, string station, string requestId, int n, bool resent = false)
    {
        var known = n % 5 != 0;
        var body = JsonSerializer.Serialize(new
        {
            // Cada lectura no registrada con su propio código: una lectura reenviada del CSV registra su lote (ADR 0023),
            // y las demás de ese código ya saldrían válidas.
            requestId, station, lotCode = known ? RegisteredLot : $"L-NO-REGISTRADO-{n}",
            occurredAt = FirstRead.AddSeconds(n).ToString("O"), resent = resent ? true : (bool?)null,
        });
        var sw = Stopwatch.StartNew();
        using var response = await client.PostAsync(Reads, new StringContent(body, Encoding.UTF8, "application/json"));
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        sw.Stop();
        var decision = new[] { "decision", "status", "error" }
            .Select(p => json.TryGetProperty(p, out var v) ? v.GetString() : null).FirstOrDefault(v => v is not null);
        return new Sample((int)response.StatusCode, decision, known ? "valid" : "review", sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>Cada estación manda sus lecturas de una en una, todas las estaciones a la vez.</summary>
    public static async Task<Sample[]> Stations(HttpClient client, int stations, int perStation)
    {
        var all = await Task.WhenAll(Enumerable.Range(1, stations).Select(async s =>
        {
            var samples = new List<Sample>();
            for (var i = 1; i <= perStation; i++) samples.Add(await Send(client, $"recepcion-{s}", $"R-{i}", i));
            return samples;
        }));
        return all.SelectMany(s => s).ToArray();
    }

    public async Task<int> Bins()
    {
        await using var db = pg.CreateContext();
        return await db.InboundBins.CountAsync();
    }

    public static async Task WaitUntil(Func<Task<bool>> condition, int seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("No se cumplió a tiempo.");
            await Task.Delay(50);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
    }
}

/// <summary>Una medición, no una prueba: corre solo con STR_MEDIR_CARGA=1.</summary>
public sealed class MeasurementFactAttribute : FactAttribute
{
    public MeasurementFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("STR_MEDIR_CARGA") != "1") Skip = Measurement.SkipReason;
    }
}

/// <summary>Una medición con varios casos: corre solo con STR_MEDIR_CARGA=1.</summary>
public sealed class MeasurementTheoryAttribute : TheoryAttribute
{
    public MeasurementTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("STR_MEDIR_CARGA") != "1") Skip = Measurement.SkipReason;
    }
}

internal static class Measurement
{
    public const string SkipReason =
        "Medición de carga: corre con STR_MEDIR_CARGA=1 (docs/pruebas/2026-12-14-carga-plc-v1.md).";
}
