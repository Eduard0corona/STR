using System.Globalization;
using System.Net.Sockets;
using Npgsql;
using Str.Infrastructure.Queries;
using Str.Integrations.Plc;
using Str.Integrations.Sizer;

namespace Str.Api.Status;

/// <summary>Ok: todo bien. Warn: algo transitorio o en espera. Bad: requiere que alguien lo atienda. Off: sin datos, o la suscripción apagada.</summary>
public enum HealthState { Ok, Warn, Bad, Off }

public sealed record ComponentHealth(string Key, string Name, HealthState State, string Message, DateTimeOffset? LastActivityAt);

public sealed record SizerHealthInput(
    bool SubscribeOnStartup,
    bool CallbackConfigured,
    string CallbackUrl,
    int ExpectedSubscriptions,
    int ResubscribeMinutes,
    SizerStatusSnapshot Status,
    SourceActivity Activity,
    DateTimeOffset RunStartedAt,
    bool CallbackIsLocalWhileSizerIsRemote = false,
    string? CallbackKeyRejected = null);

/// <param name="Activity">Los eventos del PLC en el inbox; null si la base no respondió.</param>
/// <param name="Heartbeats">El último latido de cada estación en esta corrida de STR; vacío hasta que llega el primero.</param>
/// <param name="Timeout">Sin latido en este tiempo, la estación se da por sin comunicación (Plc:HeartbeatTimeoutSeconds).</param>
public sealed record PlcHealthInput(
    SourceActivity? Activity,
    IReadOnlyList<PlcHeartbeat> Heartbeats,
    DateTimeOffset Now,
    TimeSpan Timeout);

/// <summary>
/// Cómo se ve cada componente en el dashboard. Solo usa lo que STR ya sabe (su base y lo que registró de sus llamadas
/// al Sizer y del callback): calcular la salud nunca llama al Sizer, que atiende una petición a la vez. Del PLC se sabe
/// cuándo llegó su último evento y, si ya lo manda, su último latido: solo con el latido se distingue una línea parada
/// de un PLC sin comunicación. Los problemas de conexión van antes que los eventos abandonados, para que uno viejo no
/// los tape.
/// </summary>
public static class HealthRules
{
    public static ComponentHealth Sizer(SizerHealthInput i)
    {
        const string key = "sizer", name = "Sizer";
        var a = i.Activity;
        var subs = i.Status.Subscriptions;
        var lastCall = i.Status.LastCall;
        var callback = i.Status.LastCallbackAt;
        var lateRecovery = i.Status.LastLateRecoveryAt;

        if (lastCall is { Ok: false })
            return new(key, name, HealthState.Bad,
                $"La última llamada al Sizer ({lastCall.Operation}) falló: {lastCall.Error}", lastCall.At);
        if (!i.SubscribeOnStartup)
            return new(key, name, HealthState.Off,
                "La suscripción está apagada (Sizer:SubscribeOnStartup): STR no recibe eventos del Sizer.", a.LastReceivedAt);
        if (!i.CallbackConfigured)
            return new(key, name, HealthState.Bad,
                "La suscripción está encendida, pero falta Sizer:CallbackUrl: STR no se suscribe ni recibe eventos del Sizer.",
                a.LastReceivedAt);
        // STR rechaza cada callback con esa URL (401 o 404), aunque el Sizer acepte la suscripción: sin este aviso la salud
        // mandaría a revisar la red, que está bien (ADR 0025).
        if (i.CallbackKeyRejected is { } why)
            return new(key, name, HealthState.Bad,
                $"STR rechaza cada callback del Sizer: {why}. Los eventos solo entran por la recuperación. Cambia " +
                "Sizer:CallbackUrl (la clave sale de openssl rand -hex 24) y reinicia STR.",
                a.LastReceivedAt);
        // El Sizer acepta la suscripción con cualquier dirección: si apunta a localhost, nada falla y nada llega. Un
        // callback que ya llegó demuestra que sí sirve, como un simulador en esta misma PC configurado con su IP de red.
        if (i.CallbackIsLocalWhileSizerIsRemote && callback is null)
            return new(key, name, HealthState.Bad,
                $"La dirección del callback ({i.CallbackUrl}) apunta a esta misma máquina y no ha llegado nada por ahí: si " +
                "el Sizer está en otra máquina, se manda los eventos a sí mismo. En Sizer:CallbackUrl va la IP de STR que " +
                "alcanza la PC del Sizer.",
                a.LastReceivedAt);

        var rejected = subs.Where(s => !s.Accepted).Select(s => s.EventName).ToList();
        if (rejected.Count > 0)
            return new(key, name, HealthState.Bad,
                $"El Sizer rechazó la suscripción a {string.Join(", ", rejected)}.", subs.Max(s => s.At));
        if (subs.Count < i.ExpectedSubscriptions)
            return new(key, name, HealthState.Warn,
                $"Suscribiéndose al Sizer: {subs.Count} de {i.ExpectedSubscriptions} eventos. Las llamadas van con una pausa entre una y otra.",
                subs.Count == 0 ? null : subs.Max(s => s.At));

        // El inbox también recibe lo que trae la recuperación, así que no dice si el callback funciona. Lo dicen el
        // callback mismo y una recuperación tardía: después de la primera, solo trae algo que el callback no entregó.
        if (callback is null)
            return lateRecovery is not null
                ? new(key, name, HealthState.Warn,
                    $"Los eventos del Sizer solo llegan por la recuperación, cada {i.ResubscribeMinutes} min: el Sizer no " +
                    $"ha podido mandar ninguno a {i.CallbackUrl} desde que STR arrancó. Revisa la red y el firewall.",
                    lateRecovery)
                : new(key, name, HealthState.Warn,
                    "Suscrito, pero no ha llegado ningún evento por el callback desde que STR arrancó. Si la línea está " +
                    $"trabajando, revisa que la PC del Sizer alcance {i.CallbackUrl} (red y firewall).",
                    a.LastReceivedAt);
        if (lateRecovery > callback)
            return new(key, name, HealthState.Warn,
                "Los últimos eventos del Sizer llegaron por la recuperación y no por el callback: revisa que la PC del " +
                $"Sizer siga alcanzando {i.CallbackUrl}.",
                callback);

        if (a.Abandoned > 0)
            return new(key, name, HealthState.Bad,
                $"{a.Abandoned} eventos del Sizer se abandonaron sin procesarse en el último día. Están en «Eventos que no se pudieron procesar».",
                a.LastReceivedAt);
        if (a.Retrying > 0)
            return new(key, name, HealthState.Warn, $"{a.Retrying} eventos del Sizer están reintentando.", a.LastReceivedAt);

        var latest = a.LastReceivedAt is { } l && l > callback ? l : callback;
        return new(key, name, HealthState.Ok, $"Suscrito a {subs.Count} eventos y recibiendo por el callback.", latest);
    }

    public static ComponentHealth Plc(PlcHealthInput i)
    {
        const string key = "plc", name = "PLC";
        var a = i.Activity;
        var beats = i.Heartbeats;
        DateTimeOffset? lastBeat = beats.Count == 0 ? null : beats.Max(b => b.ReceivedAt);

        // Una estación que dejó de mandar latido es un problema de conexión: va antes que los eventos abandonados.
        var silent = beats.Where(b => i.Now - b.ReceivedAt > i.Timeout).ToList();
        if (silent.Count > 0)
        {
            var who = silent.Count == 1
                ? (beats.Count == 1 ? $"del PLC ({silent[0].Station})" : $"de {silent[0].Station}") +
                  $" desde hace {Ago(i.Now - silent[0].ReceivedAt)}"
                : "de " + string.Join(", ", silent.Select(b => $"{b.Station} (hace {Ago(i.Now - b.ReceivedAt)})"));
            return new(key, name, HealthState.Bad,
                $"No llega el latido {who}: sin comunicación con STR. Revisa la red entre el PLC y STR. " +
                $"Se da por perdida tras {(int)i.Timeout.TotalSeconds} s sin latido (Plc:HeartbeatTimeoutSeconds).",
                silent.Max(b => b.ReceivedAt));
        }

        if (a is null)
            return lastBeat is { } alive
                ? new(key, name, HealthState.Ok,
                    $"Con comunicación: último latido hace {Ago(i.Now - alive)}. Los eventos no se pueden consultar: la base no responde.",
                    alive)
                : WithoutDatabase(key, name);

        if (a.Abandoned > 0)
            return new(key, name, HealthState.Bad,
                $"{a.Abandoned} eventos del PLC se abandonaron sin procesarse en el último día. Están en «Eventos que no se pudieron procesar».",
                Latest(a.LastReceivedAt, lastBeat));
        if (a.Retrying > 0)
            return new(key, name, HealthState.Warn, $"{a.Retrying} eventos del PLC están reintentando.",
                Latest(a.LastReceivedAt, lastBeat));

        if (lastBeat is { } beat)
            return new(key, name, HealthState.Ok,
                $"Con comunicación: último latido hace {Ago(i.Now - beat)}." +
                (a.LastReceivedAt is null ? " Todavía no llega ningún evento." : " Recibiendo eventos."),
                Latest(a.LastReceivedAt, beat));

        if (a.LastReceivedAt is null)
            return new(key, name, HealthState.Off, "Todavía no llega ningún evento ni latido del PLC.", null);
        return new(key, name, HealthState.Ok,
            "Recibiendo eventos. Todavía no llega ningún latido: una línea parada y un PLC sin comunicación se ven igual.",
            a.LastReceivedAt);
    }

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a > b ? a : b;

    /// <summary>Un tiempo transcurrido corto y legible: «45 s», «3 min», «2 h».</summary>
    internal static string Ago(TimeSpan t) =>
        t.TotalSeconds < 90 ? $"{Math.Max(0, (int)t.TotalSeconds)} s"
        : t.TotalMinutes < 90 ? $"{(int)t.TotalMinutes} min"
        : $"{(int)t.TotalHours} h";

    public static ComponentHealth Erp(OutboxActivity o, string destination)
    {
        const string key = "erp", name = "ERP";
        if (o.Failing > 0)
            return new(key, name, HealthState.Bad,
                $"{o.Failing} envíos a «{destination}» están fallando y se reintentan." +
                (o.LastError is null ? "" : $" Último error: {o.LastError}"),
                o.LastSentAt);
        if (o.Pending > 0)
            return new(key, name, HealthState.Ok, $"{o.Pending} envíos en cola hacia «{destination}».", o.LastSentAt);
        if (o.LastSentAt is null)
            return new(key, name, HealthState.Off, $"Todavía no se ha enviado nada a «{destination}».", null);
        return new(key, name, HealthState.Ok, $"Al día con «{destination}».", o.LastSentAt);
    }

    /// <summary>
    /// Si el último respaldo está al día. No depende de la base: el aviso tiene que seguir aunque la base no responda,
    /// que es cuando más importa tener un respaldo.
    /// </summary>
    /// <summary>Cuánto puede adelantarse la fecha del último respaldo a la hora de STR sin que cuente como reloj mal.</summary>
    public static readonly TimeSpan BackupClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Solo aparece con el Simulador encendido, y siempre en rojo: lo que manda se liga con los packs, bins y pesos reales,
    /// así que en planta no puede quedarse encendido sin que se vea, también en las pantallas de salud.
    /// </summary>
    public static ComponentHealth SimulatorOn() => new("simulator", "Simulador", HealthState.Bad,
        "El Simulador de la línea está encendido (Simulator:Enabled): lo que mande se liga con los packs, bins y pesos " +
        "reales. Apágalo en cuanto pase fruta.", null);

    public static ComponentHealth Backup(BackupSnapshot? b, DateTimeOffset now, TimeSpan maxAge)
    {
        const string key = "backup", name = "Respaldo";
        if (b is null)
            return new(key, name, HealthState.Off, "No se vigila: Backup:Directory está vacío.", null);
        if (b.Error is not null)
            return new(key, name, HealthState.Bad, $"No se puede leer {b.Directory}: {b.Error}.", null);
        if (b.LastAt is not { } last)
            return new(key, name, HealthState.Warn,
                $"Todavía no hay ningún respaldo en {b.Directory}. Se hace cada noche, o a mano con " +
                "«sudo systemctl start str-backup.service».", null);

        var detail = $"{b.LastFile}, {Size(b.LastSizeBytes ?? 0)}; {b.Count} en la carpeta";
        // Un archivo con fecha futura sería siempre el más nuevo y la tarjeta seguiría en verde aunque los respaldos
        // dejaran de hacerse: pasa si el reloj del servidor estuvo adelantado una noche. Unos minutos de diferencia sí
        // se toleran.
        if (last - now > BackupClockSkew)
            return new(key, name, HealthState.Bad,
                $"El último respaldo tiene fecha {Ago(last - now)} en el futuro ({detail}): revisa el reloj del " +
                "servidor. Mientras ese archivo esté ahí, no se sabe si los respaldos se están haciendo.", last);
        var age = now - last < TimeSpan.Zero ? TimeSpan.Zero : now - last;
        if (age > maxAge)
            return new(key, name, HealthState.Bad,
                $"El último respaldo es de hace {Ago(age)} ({detail}): no hay uno de las últimas " +
                $"{(int)maxAge.TotalHours} h (Backup:MaxAgeHours). Revisa «journalctl -u str-backup».", last);
        return new(key, name, HealthState.Ok, $"Último respaldo hace {Ago(age)} ({detail}).", last);
    }

    /// <summary>Un mes de aviso: reemitirlo pide la llave de la autoridad, que no vive en el servidor (ADR 0021).</summary>
    public static readonly TimeSpan CertificateWarning = TimeSpan.FromDays(30);

    /// <summary>Si el certificado HTTPS sigue vigente. Vencido, los navegadores rechazan el dashboard.</summary>
    public static ComponentHealth Certificate(CertificateSnapshot? c, DateTimeOffset now)
    {
        const string key = "certificate", name = "Certificado";
        if (c is null) return new(key, name, HealthState.Off, "No se usa HTTPS.", null);
        if (c.Error is not null || c.NotAfter is not { } notAfter)
            return new(key, name, HealthState.Bad, $"No se puede leer {c.Path}: {c.Error}.", null);

        var date = notAfter.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (notAfter <= now)
            return new(key, name, HealthState.Bad,
                $"El certificado venció el {date}: los navegadores rechazan el dashboard. Reemítelo con " +
                "«deploy/certificados.sh servidor» y reinicia STR (docs/despliegue.md).", null);
        var days = (int)Math.Floor((notAfter - now).TotalDays);
        if (notAfter - now <= CertificateWarning)
            return new(key, name, HealthState.Warn,
                $"El certificado vence en {days} días ({date}). Reemítelo con «deploy/certificados.sh servidor» y reinicia STR: hasta entonces sigue usando el de ahora.", null);
        return new(key, name, HealthState.Ok, $"Vigente hasta el {date}.", null);
    }

    internal static string Size(long bytes) =>
        bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} KB"
        : bytes < 1024L * 1024 * 1024 ? $"{bytes / (1024 * 1024)} MB"
        : (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";

    public static ComponentHealth Database(Exception? error) => error is null
        ? new("database", "Base de datos", HealthState.Ok, "Responde.", null)
        : new("database", "Base de datos", HealthState.Bad, $"No responde: {DatabaseError(error)}", null);

    /// <summary>
    /// Un texto propio por tipo de falla. El mensaje de Npgsql puede traer el usuario de la base (por ejemplo, al
    /// rechazar la contraseña), y el estado se ve sin iniciar sesión (E3): el mensaje completo va solo al log. Se
    /// recorre la cadena de excepciones porque EF Core envuelve las fallas de conexión en una InvalidOperationException.
    /// </summary>
    public static string DatabaseError(Exception error)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case PostgresException { SqlState: "28P01" or "28000" }:
                    return "rechazó el usuario o la contraseña de ConnectionStrings:Str.";
                case PostgresException { SqlState: "3D000" }:
                    return "la base de datos no existe.";
                case PostgresException { SqlState: "57P03" }:
                    return "el servidor está arrancando o no acepta conexiones todavía.";
                case PostgresException pg:
                    return $"PostgreSQL respondió con el error {pg.SqlState}; el detalle está en el log.";
                case TimeoutException:
                    return "no respondió a tiempo.";
                case SocketException:
                    return "no se pudo conectar al servidor.";
            }
        }
        return "falló la consulta; el detalle está en el log.";
    }

    /// <summary>Lo que no se puede calcular sin la base: se muestra apagado, no como falla propia.</summary>
    public static ComponentHealth WithoutDatabase(string key, string name) =>
        new(key, name, HealthState.Off, "Sin datos: la base no responde.", null);
}
