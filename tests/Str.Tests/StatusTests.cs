using System.Net.Sockets;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Str.Api.Status;
using Str.Application.Traceability;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Queries;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>Lo que el estado del dashboard lee de la base: el último evento de cada origen y los envíos al ERP.</summary>
[Collection(PostgresCollection.Name)]
public sealed class StatusQueriesTests(PostgresFixture pg) : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    public Task InitializeAsync() => pg.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Add(params object[] rows)
    {
        await using var db = pg.CreateContext();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    private static InboxMessage Inbox(string source, string key, int minute, bool processed, int attempts = 0) => new()
    {
        Source = source,
        MessageKey = key,
        EventType = "Prueba",
        Payload = "{}",
        ReceivedAt = T0.AddMinutes(minute),
        ProcessedAt = processed ? T0.AddMinutes(minute) : null,
        Attempts = attempts,
    };

    private static OutboxMessage Outbox(string key, int? sentMinute, int attempts = 0, string? error = null) => new()
    {
        Destination = "log",
        IdempotencyKey = key,
        MessageType = "OutboundBin",
        Payload = "{}",
        CreatedAt = T0,
        NextAttemptAt = T0,
        ProcessedAt = sentMinute is { } m ? T0.AddMinutes(m) : null,
        Attempts = attempts,
        LastError = error,
    };

    private async Task<T> Query<T>(Func<StatusQueries, Task<T>> query)
    {
        await using var db = pg.CreateContext();
        return await query(new StatusQueries(db));
    }

    [Fact]
    public async Task A_source_reports_its_last_event_and_what_is_still_pending_retrying_or_abandoned()
    {
        await Add(
            Inbox("sizer", "viejo", -2000, processed: false, attempts: 10),
            Inbox("sizer", "a", 0, processed: true),
            Inbox("sizer", "b", 1, processed: false),
            Inbox("sizer", "c", 2, processed: false, attempts: 3),
            Inbox("sizer", "d", 3, processed: false, attempts: 10),
            Inbox("plc", "e", 9, processed: true));
        var since = T0.AddDays(-1);

        var sizer = await Query(q => q.SourceAsync("sizer", since, Ct));
        var plc = await Query(q => q.SourceAsync("plc", since, Ct));
        var none = await Query(q => q.SourceAsync("otro", since, Ct));

        // El abandonado de hace más de un día no cuenta como abandonado, pero sigue sin procesarse.
        Assert.Equal(new SourceActivity("sizer", T0.AddMinutes(3), 4, 1, 1), sizer);
        Assert.Equal(new SourceActivity("plc", T0.AddMinutes(9), 0, 0, 0), plc);
        Assert.Equal(new SourceActivity("otro", null, 0, 0, 0), none);
    }

    [Fact]
    public async Task The_outbox_reports_pending_failing_last_sent_and_the_latest_error()
    {
        Assert.Equal(new OutboxActivity(0, 0, null, null), await Query(q => q.OutboxAsync(Ct)));

        await Add(
            Outbox("enviado", sentMinute: 5),
            Outbox("en-cola", sentMinute: null),
            Outbox("viejo", sentMinute: null, attempts: 1, error: "error viejo"),
            Outbox("fallando", sentMinute: null, attempts: 2, error: "timeout"));

        Assert.Equal(new OutboxActivity(3, 2, T0.AddMinutes(5), "timeout"), await Query(q => q.OutboxAsync(Ct)));
    }

    [Fact]
    public async Task Downtime_comes_newest_first_including_a_gap_that_began_before_the_window()
    {
        // La ventana es de 30 días: el primer hueco empieza antes (a los 31) y termina dentro (a los 29).
        await Add(
            new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddDays(-39), LastSeenAt = T0.AddDays(-31), StoppedAt = T0.AddDays(-31) },
            new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddDays(-29), LastSeenAt = T0.AddHours(-3) },
            new ServiceRun { Id = Guid.NewGuid(), StartedAt = T0.AddHours(-2), LastSeenAt = T0 });

        var gaps = await Query(q => q.DowntimeAsync(T0.AddDays(-30), T0, Ct));

        Assert.Equal(
            new[] { new Downtime(T0.AddHours(-3), T0.AddHours(-2), false), new Downtime(T0.AddDays(-31), T0.AddDays(-29), true) },
            gaps);
    }
}

/// <summary>Cómo se ve cada componente. Solo usa lo que STR ya sabe: nunca llama al Sizer.</summary>
public sealed class HealthRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
    private const string Callback = "http://172.16.50.130:5080/integrations/sizer/events";
    private static readonly string[] Events = ["PackComplete", "BatchChangeStarted", "BatchChange", "BatchStageChanged"];

    private static SizerSubscriptionOutcome Sub(string name, bool accepted = true) => new(name, accepted, Start.AddSeconds(5));

    private static SizerHealthInput Sizer(
        bool subscribe = true,
        IReadOnlyList<SizerSubscriptionOutcome>? subs = null,
        SizerCallOutcome? lastCall = null,
        DateTimeOffset? lastEvent = null,
        DateTimeOffset? lastCallback = null,
        DateTimeOffset? lateRecovery = null,
        bool callbackConfigured = true,
        int retrying = 0,
        int abandoned = 0,
        bool callbackLocal = false,
        string? keyRejected = null) => new(
            subscribe,
            callbackConfigured,
            Callback,
            Events.Length,
            10,
            new SizerStatusSnapshot(
                lastCall, lastCall is { Ok: false } ? lastCall : null, subs ?? Events.Select(e => Sub(e)).ToList(), lastCallback,
                lateRecovery),
            new SourceActivity("sizer", lastEvent, retrying + abandoned, retrying, abandoned),
            Start,
            callbackLocal,
            keyRejected);

    [Fact]
    public void A_callback_key_str_rejects_puts_the_sizer_in_red_with_the_key_as_the_reason()
    {
        // Aunque el callback no haya llegado nunca, la causa es la clave, no la red.
        var h = HealthRules.Sizer(Sizer(keyRejected: "la clave tiene 5 caracteres y pide al menos 24"));

        Assert.Equal(HealthState.Bad, h.State);
        Assert.Contains("rechaza cada callback", h.Message);
        Assert.Contains("5 caracteres", h.Message);
        Assert.DoesNotContain("firewall", h.Message);
    }

    [Theory]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events/CLAVE", "5 caracteres")]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/event/0123456789abcdef0123456789", "no se pudo leer")]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events/0123456789abcdef01234567", null)]
    [InlineData("http://172.16.50.130:5080/integrations/sizer/events", null)]
    [InlineData("", null)]
    public void The_status_says_when_the_configured_key_is_rejected(string url, string? expected)
    {
        var why = SystemStatus.CallbackKeyRejected(new SizerOptions { CallbackUrl = url });

        if (expected is null) Assert.Null(why);
        else Assert.Contains(expected, why);
    }

    [Fact]
    public void With_the_subscription_off_the_sizer_shows_as_off()
    {
        var h = HealthRules.Sizer(Sizer(subscribe: false, subs: []));

        Assert.Equal(HealthState.Off, h.State);
        Assert.Contains("Sizer:SubscribeOnStartup", h.Message);
    }

    [Fact]
    public void A_subscription_turned_on_without_a_callback_address_says_which_setting_is_missing()
    {
        var h = HealthRules.Sizer(Sizer(subs: [], callbackConfigured: false));

        Assert.Equal(HealthState.Bad, h.State);
        Assert.Contains("Sizer:CallbackUrl", h.Message);
    }

    [Fact]
    public void A_callback_address_on_localhost_with_the_sizer_elsewhere_is_bad_and_says_what_to_put()
    {
        // El Sizer acepta la suscripción y responde bien: sin esta regla, la tarjeta quedaría esperando eventos.
        var h = HealthRules.Sizer(Sizer(callbackLocal: true));
        var off = HealthRules.Sizer(Sizer(subscribe: false, subs: [], callbackLocal: true));
        // Un simulador en esta misma PC, configurado con su IP de red: el callback llega y la dirección sirve.
        var arriving = HealthRules.Sizer(Sizer(
            callbackLocal: true, lastEvent: Start.AddMinutes(2), lastCallback: Start.AddMinutes(2)));

        Assert.Equal(HealthState.Bad, h.State);
        Assert.Contains(Callback, h.Message);
        Assert.Contains("Sizer:CallbackUrl", h.Message);
        Assert.Equal(HealthState.Off, off.State);
        Assert.Equal(HealthState.Ok, arriving.State);
    }

    [Fact]
    public void A_failed_call_is_bad_even_with_the_subscription_off_and_names_the_method_and_error()
    {
        var failed = new SizerCallOutcome("GetOutlets", Start.AddMinutes(1), false, "Connection refused");

        var h = HealthRules.Sizer(Sizer(subscribe: false, subs: [], lastCall: failed));

        Assert.Equal(HealthState.Bad, h.State);
        Assert.Contains("GetOutlets", h.Message);
        Assert.Contains("Connection refused", h.Message);
        Assert.Equal(failed.At, h.LastActivityAt);
    }

    [Fact]
    public void A_rejected_subscription_is_bad_and_names_only_the_rejected_events()
    {
        var subs = Events.Select(e => Sub(e, accepted: e != "PackComplete")).ToList();

        var h = HealthRules.Sizer(Sizer(subs: subs, lastEvent: Start.AddMinutes(2)));

        Assert.Equal(HealthState.Bad, h.State);
        Assert.Contains("PackComplete", h.Message);
        Assert.DoesNotContain("BatchChange", h.Message);
        Assert.DoesNotContain("BatchStageChanged", h.Message);
    }

    [Fact]
    public void While_subscribing_the_sizer_waits()
    {
        var h = HealthRules.Sizer(Sizer(subs: [Sub("PackComplete")]));

        Assert.Equal(HealthState.Warn, h.State);
        Assert.Contains("1 de 4", h.Message);
    }

    [Fact]
    public void Subscribed_without_any_callback_since_str_started_points_to_the_callback_address()
    {
        var never = HealthRules.Sizer(Sizer(lastEvent: null));
        var beforeStart = HealthRules.Sizer(Sizer(lastEvent: Start.AddMinutes(-5)));

        Assert.Equal(HealthState.Warn, never.State);
        Assert.Contains(Callback, never.Message);
        Assert.Equal(HealthState.Warn, beforeStart.State);
    }

    [Fact]
    public void Events_that_only_arrive_by_a_late_recovery_do_not_make_the_callback_look_fine()
    {
        // El callback está bloqueado: una recuperación posterior a la primera trae eventos nuevos y el inbox se ve al día.
        var recoveredOnly = HealthRules.Sizer(Sizer(lastEvent: Start.AddMinutes(10), lateRecovery: Start.AddMinutes(10)));
        var callbackStopped = HealthRules.Sizer(Sizer(
            lastEvent: Start.AddMinutes(30), lastCallback: Start.AddMinutes(5), lateRecovery: Start.AddMinutes(30)));

        Assert.Equal(HealthState.Warn, recoveredOnly.State);
        Assert.Contains("solo llegan por la recuperación", recoveredOnly.Message);
        Assert.Contains(Callback, recoveredOnly.Message);
        Assert.Equal(HealthState.Warn, callbackStopped.State);
        Assert.Equal(Start.AddMinutes(5), callbackStopped.LastActivityAt);
    }

    [Fact]
    public void A_callback_after_a_late_recovery_turns_the_sizer_back_to_ok()
    {
        // Un evento que la resincronización trajo antes que su callback, o un corte breve de red: en cuanto el callback
        // vuelve a llegar, funciona, y el amarillo no puede quedarse hasta reiniciar STR.
        var after = HealthRules.Sizer(Sizer(
            lastEvent: Start.AddMinutes(12), lastCallback: Start.AddMinutes(12), lateRecovery: Start.AddMinutes(10)));
        var sameInstant = HealthRules.Sizer(Sizer(
            lastEvent: Start.AddMinutes(10), lastCallback: Start.AddMinutes(10), lateRecovery: Start.AddMinutes(10)));

        Assert.Equal(HealthState.Ok, after.State);
        Assert.Equal(Start.AddMinutes(12), after.LastActivityAt);
        Assert.Equal(HealthState.Ok, sameInstant.State);
    }

    [Fact]
    public void After_a_restart_the_first_recovery_does_not_blame_the_network()
    {
        // STR se reinició con la línea parada: la primera recuperación trajo lo de antes y el callback no recibe nada.
        var h = HealthRules.Sizer(Sizer(lastEvent: Start.AddSeconds(30)));

        Assert.Equal(HealthState.Warn, h.State);
        Assert.DoesNotContain("solo llegan por la recuperación", h.Message);
        Assert.Contains("Si la línea está trabajando", h.Message);
    }

    [Fact]
    public void Receiving_by_the_callback_is_ok_with_the_latest_of_the_last_event_and_the_last_callback()
    {
        // La recuperación inicial puede meter un evento después del último callback, y un callback repetido no entra
        // al inbox: la última actividad es la más reciente de las dos.
        var eventLater = HealthRules.Sizer(Sizer(lastEvent: Start.AddMinutes(4), lastCallback: Start.AddMinutes(3)));
        var callbackLater = HealthRules.Sizer(Sizer(lastEvent: Start.AddMinutes(3), lastCallback: Start.AddMinutes(4)));

        Assert.Equal(HealthState.Ok, eventLater.State);
        Assert.Equal(Start.AddMinutes(4), eventLater.LastActivityAt);
        Assert.Equal(HealthState.Ok, callbackLater.State);
        Assert.Equal(Start.AddMinutes(4), callbackLater.LastActivityAt);
    }

    [Fact]
    public void Abandoned_events_do_not_hide_a_connection_problem_and_retrying_ones_are_a_warning()
    {
        var failed = new SizerCallOutcome("Subscribe", Start, false, "timeout");
        var ok = Start.AddMinutes(3);

        Assert.Contains("timeout", HealthRules.Sizer(Sizer(lastCall: failed, abandoned: 2)).Message);
        Assert.Contains(Callback, HealthRules.Sizer(Sizer(lastEvent: null, abandoned: 2)).Message);
        Assert.Equal(HealthState.Bad, HealthRules.Sizer(Sizer(lastEvent: ok, lastCallback: ok, abandoned: 2)).State);
        Assert.Equal(HealthState.Warn, HealthRules.Sizer(Sizer(lastEvent: ok, lastCallback: ok, retrying: 1)).State);
    }

    [Fact]
    public void Database_errors_are_shown_without_the_npgsql_message_that_can_carry_the_user()
    {
        var auth = HealthRules.Database(new PostgresException(
            "password authentication failed for user \"operador_db\"", "FATAL", "FATAL", "28P01"));
        var unreachable = HealthRules.Database(new NpgsqlException("Failed to connect to 10.0.0.5:5432", new SocketException(111)));
        // Así llega de EF Core: la falla de conexión envuelta en una InvalidOperationException.
        var wrapped = HealthRules.Database(new InvalidOperationException(
            "An exception has been raised that is likely due to a transient failure.",
            new NpgsqlException("Failed to connect to 10.0.0.5:5432", new SocketException(111))));
        var other = HealthRules.Database(new InvalidOperationException("Host=10.0.0.5;Username=operador_db"));

        Assert.Equal(HealthState.Bad, auth.State);
        Assert.Contains("usuario o la contraseña", auth.Message);
        Assert.Contains("no se pudo conectar", unreachable.Message);
        Assert.Contains("no se pudo conectar", wrapped.Message);
        Assert.All(new[] { auth, unreachable, wrapped, other }, h => Assert.DoesNotContain("operador_db", h.Message));
        Assert.All(new[] { auth, unreachable, wrapped, other }, h => Assert.DoesNotContain("10.0.0.5", h.Message));
    }

    private static readonly TimeSpan PlcTimeout = TimeSpan.FromSeconds(30);

    private static ComponentHealth Plc(
        DateTimeOffset? lastEvent = null, int retrying = 0, int abandoned = 0, params (string Station, int SecondsAgo)[] beats) =>
        HealthRules.Plc(new PlcHealthInput(
            new SourceActivity("plc", lastEvent, retrying + abandoned, retrying, abandoned),
            beats.Select(b => new PlcHeartbeat(b.Station, Start.AddSeconds(-b.SecondsAgo))).ToList(),
            Start,
            PlcTimeout));

    [Fact]
    public void Without_a_heartbeat_the_plc_is_off_until_its_first_event_and_reports_failures()
    {
        Assert.Equal(HealthState.Off, Plc().State);
        Assert.Equal(HealthState.Warn, Plc(Start, retrying: 1).State);
        Assert.Equal(HealthState.Bad, Plc(Start, retrying: 1, abandoned: 1).State);

        var events = Plc(Start);
        Assert.Equal(HealthState.Ok, events.State);
        // Sin latido no se puede afirmar que haya comunicación: el dashboard lo dice.
        Assert.Contains("Todavía no llega ningún latido", events.Message);
    }

    [Fact]
    public void A_recent_heartbeat_means_communication_even_without_events()
    {
        var h = Plc(beats: ("plc", 4));

        Assert.Equal(HealthState.Ok, h.State);
        Assert.Contains("Con comunicación: último latido hace 4 s.", h.Message);
        Assert.Contains("Todavía no llega ningún evento", h.Message);
        Assert.Equal(Start.AddSeconds(-4), h.LastActivityAt);
    }

    [Fact]
    public void A_heartbeat_older_than_the_timeout_is_a_lost_connection_even_with_events()
    {
        var h = Plc(Start, beats: ("plc", 31));

        Assert.Equal(HealthState.Bad, h.State);
        Assert.Contains("No llega el latido del PLC (plc) desde hace 31 s", h.Message);
        Assert.Contains("Plc:HeartbeatTimeoutSeconds", h.Message);
        Assert.Equal(Start.AddSeconds(-31), h.LastActivityAt);
        // Justo en el límite todavía cuenta como comunicación.
        Assert.Equal(HealthState.Ok, Plc(beats: ("plc", 30)).State);
    }

    [Fact]
    public void Without_the_database_the_heartbeat_still_tells_whether_the_plc_is_reachable()
    {
        ComponentHealth WithoutDb(params (string Station, int SecondsAgo)[] beats) => HealthRules.Plc(new PlcHealthInput(
            null, beats.Select(b => new PlcHeartbeat(b.Station, Start.AddSeconds(-b.SecondsAgo))).ToList(), Start, PlcTimeout));

        var silent = WithoutDb(("recepcion-1", 300));
        Assert.Equal(HealthState.Bad, silent.State);
        Assert.Contains("No llega el latido del PLC (recepcion-1) desde hace 5 min", silent.Message);

        var alive = WithoutDb(("recepcion-1", 4));
        Assert.Equal(HealthState.Ok, alive.State);
        Assert.Contains("la base no responde", alive.Message);

        var none = WithoutDb();
        Assert.Equal(HealthState.Off, none.State);
        Assert.Equal("Sin datos: la base no responde.", none.Message);
    }

    [Fact]
    public void A_silent_station_stays_red_however_long_ago_it_went_quiet()
    {
        // No caduca: un PLC sin comunicación toda la noche no puede amanecer en verde. Una estación que ya no existe
        // se limpia al reiniciar STR (docs/operacion.md).
        var h = Plc(Start.AddHours(-12), beats: [("plc", 3), ("prueba", 12 * 3600)]);

        Assert.Equal(HealthState.Bad, h.State);
        Assert.Contains("No llega el latido de prueba desde hace 12 h", h.Message);
    }

    [Fact]
    public void Only_the_silent_stations_are_named_and_the_lost_connection_goes_before_abandoned_events()
    {
        var one = Plc(beats: [("binfiller-3", 5), ("recepcion-1", 120)]);
        Assert.Equal(HealthState.Bad, one.State);
        Assert.Contains("No llega el latido de recepcion-1 desde hace 2 min", one.Message);
        Assert.DoesNotContain("binfiller-3", one.Message);

        var two = Plc(beats: [("binfiller-3", 40), ("recepcion-1", 120)]);
        Assert.Contains("de binfiller-3 (hace 40 s), recepcion-1 (hace 2 min)", two.Message);

        // Con la comunicación viva, los eventos abandonados siguen en rojo.
        var abandoned = Plc(Start, abandoned: 2, beats: ("plc", 3));
        Assert.Equal(HealthState.Bad, abandoned.State);
        Assert.Contains("2 eventos del PLC se abandonaron", abandoned.Message);
        var lostFirst = Plc(Start, abandoned: 2, beats: ("plc", 60));
        Assert.Contains("No llega el latido", lostFirst.Message);
    }

    [Fact]
    public void The_erp_is_bad_while_sends_fail_and_shows_the_last_error()
    {
        Assert.Equal(HealthState.Off, HealthRules.Erp(new OutboxActivity(0, 0, null, null), "log").State);
        Assert.Equal(HealthState.Ok, HealthRules.Erp(new OutboxActivity(2, 0, Start, null), "log").State);
        Assert.Equal(HealthState.Ok, HealthRules.Erp(new OutboxActivity(0, 0, Start, null), "log").State);

        var failing = HealthRules.Erp(new OutboxActivity(3, 1, Start, "503 Service Unavailable"), "sap");
        Assert.Equal(HealthState.Bad, failing.State);
        Assert.Contains("503 Service Unavailable", failing.Message);
        Assert.Contains("sap", failing.Message);
    }
}

/// <summary>La configuración que muestra el dashboard: nunca lleva secretos, porque no hay usuarios todavía (E3).</summary>
public sealed class StatusConfigTests
{
    private sealed class Env : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "Str.Api";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static string Json(IConfiguration config, SizerOptions? sizer = null, TraceabilityOptions? trace = null) =>
        JsonSerializer.Serialize(StatusConfig.Build(
            sizer ?? new SizerOptions(), new PlcOptions(), trace ?? new TraceabilityOptions(), new BackupOptions(), config,
            new Env()));

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void The_connection_string_shows_only_server_and_database_never_user_or_password()
    {
        var json = Json(Config(("ConnectionStrings:Str", "Host=10.0.0.5;Port=5433;Database=trazab;Username=operador_db;Password=s3cr3t")));

        Assert.Contains("10.0.0.5:5433", json);
        Assert.Contains("trazab", json);
        Assert.DoesNotContain("s3cr3t", json);
        Assert.DoesNotContain("operador_db", json);
    }

    [Fact]
    public void The_callback_key_is_never_shown_only_whether_there_is_one()
    {
        var sizer = new SizerOptions { CallbackUrl = "http://172.16.50.130:5080/integrations/sizer/events/k-0123456789abcdef0123456789" };

        var json = Json(Config(), sizer);

        Assert.DoesNotContain("k-0123456789abcdef0123456789", json);
        Assert.Contains("/integrations/sizer/events/****", json);
        Assert.Contains("configurada", json);
    }

    [Fact]
    public void Urls_lose_any_user_or_password_and_invalid_ones_are_not_echoed()
    {
        // Contraseñas que no se confundan con texto de la pantalla («Clave del callback: sin clave»).
        var sizer = new SizerOptions { BaseUrl = "http://admin:pw-secreta-1@192.168.1.50:8001/", CallbackUrl = "no-es-url pw-secreta-2" };

        var json = Json(Config(), sizer);

        Assert.Contains("http://192.168.1.50:8001/", json);
        Assert.DoesNotContain("pw-secreta", json);
        Assert.DoesNotContain("admin", json);
    }

    [Fact]
    public void Kestrel_endpoints_are_shown_with_the_certificate_but_not_its_key()
    {
        var sections = StatusConfig.Build(new SizerOptions(), new PlcOptions(), new TraceabilityOptions(), new BackupOptions(),
            Config(("Kestrel:Endpoints:Https:Url", "https://0.0.0.0:443"),
                ("Kestrel:Endpoints:Http:Url", "http://0.0.0.0:5080"),
                ("Kestrel:Endpoints:Https:Certificate:Path", "/etc/str/tls/str.crt"),
                ("Kestrel:Endpoints:Https:Certificate:KeyPath", "/etc/str/tls/str.key")),
            new Env());
        var items = sections.SelectMany(s => s.Items).ToDictionary(i => i.Key + "|" + i.Label, i => i.Value);

        Assert.Equal("https://0.0.0.0:443, http://0.0.0.0:5080", items["Kestrel:Endpoints|Escucha en"]);
        Assert.Equal("/etc/str/tls/str.crt", items["Kestrel:Endpoints:Https:Certificate:Path|Certificado HTTPS"]);
        Assert.DoesNotContain(sections.SelectMany(s => s.Items), i => i.Value.Contains("str.key"));
    }

    [Fact]
    public void Empty_bin_outlets_read_as_all_and_flags_read_as_yes_or_no()
    {
        var sections = StatusConfig.Build(
            new SizerOptions { SubscribeOnStartup = true }, new PlcOptions { HeartbeatTimeoutSeconds = 45 },
            new TraceabilityOptions(), new BackupOptions(), Config(), new Env());
        var items = sections.SelectMany(s => s.Items).ToDictionary(i => i.Key + "|" + i.Label, i => i.Value);

        Assert.Equal("todas", items["Traceability:BinOutletIds|Salidas que llenan bins"]);
        Assert.Equal("sí", items["Sizer:SubscribeOnStartup|Suscribirse al arrancar"]);
        Assert.Equal("no", items["Traceability:ActivateBatchesInSizer|Activar lotes en el Sizer"]);
        Assert.Equal("45 s", items["Plc:HeartbeatTimeoutSeconds|Sin comunicación si no llega latido en"]);
        Assert.Equal("sin configurar: no se vigila", items["Backup:Directory|Carpeta de respaldos"]);
        Assert.Equal("26 h", items["Backup:MaxAgeHours|En rojo si el último tiene más de"]);
    }
}

/// <summary>Lo que el estado sabe del Sizer sin llamarlo: el callback y lo que trajo cada recuperación.</summary>
public sealed class SizerConnectionStatusTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Only_a_recovery_after_the_first_sync_that_adds_events_counts_as_late()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(T0);
        var status = new SizerConnectionStatus(time);

        status.Recovered(added: 12, initialSync: true);
        time.Advance(TimeSpan.FromMinutes(10));
        status.Recovered(added: 0, initialSync: false);
        Assert.Null(status.Snapshot().LastLateRecoveryAt);

        time.Advance(TimeSpan.FromMinutes(10));
        status.Recovered(added: 3, initialSync: false);
        Assert.Equal(T0.AddMinutes(20), status.Snapshot().LastLateRecoveryAt);

        time.Advance(TimeSpan.FromMinutes(1));
        status.CallbackReceived();
        Assert.Equal(T0.AddMinutes(21), status.Snapshot().LastCallbackAt);
    }
}

public sealed class SizerCallbackAddressTests
{
    private const string Remote = "http://172.16.50.177:8001/";
    private const string Path = "/integrations/sizer/events";

    [Theory]
    [InlineData(Remote, "http://localhost:5080" + Path, true)]
    [InlineData(Remote, "http://127.0.0.1:5080" + Path, true)]
    [InlineData(Remote, "http://[::1]:5080" + Path, true)]
    [InlineData(Remote, "http://172.16.50.130:5080" + Path, false)]
    // Un simulador en la misma máquina sí alcanza localhost.
    [InlineData("http://localhost:8001/", "http://localhost:5080" + Path, false)]
    // Sin la dirección del Sizer, o sin una dirección de callback válida, no se puede saber.
    [InlineData("", "http://localhost:5080" + Path, false)]
    [InlineData(Remote, "", false)]
    [InlineData(Remote, "no es una dirección", false)]
    public void A_callback_on_this_machine_only_counts_when_the_sizer_is_on_another(
        string baseUrl, string callbackUrl, bool expected) =>
        Assert.Equal(expected, SizerCallbackAddress.IsLocalWhileSizerIsRemote(baseUrl, callbackUrl));
}
