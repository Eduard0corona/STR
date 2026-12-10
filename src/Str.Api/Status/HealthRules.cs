using System.Net.Sockets;
using Npgsql;
using Str.Infrastructure.Queries;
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
    bool CallbackIsLocalWhileSizerIsRemote = false);

/// <summary>
/// Cómo se ve cada componente en el dashboard. Solo usa lo que STR ya sabe (su base y lo que registró de sus llamadas
/// al Sizer y del callback): calcular la salud nunca llama al Sizer, que atiende una petición a la vez. Del PLC solo se
/// sabe cuándo llegó su último evento: sin un latido (pregunta M10), una línea parada y un PLC sin comunicación se ven
/// igual. Los problemas de conexión van antes que los eventos abandonados, para que uno viejo no los tape.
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

    public static ComponentHealth Plc(SourceActivity a)
    {
        const string key = "plc", name = "PLC";
        if (a.Abandoned > 0)
            return new(key, name, HealthState.Bad,
                $"{a.Abandoned} eventos del PLC se abandonaron sin procesarse en el último día. Están en «Eventos que no se pudieron procesar».",
                a.LastReceivedAt);
        if (a.Retrying > 0)
            return new(key, name, HealthState.Warn, $"{a.Retrying} eventos del PLC están reintentando.", a.LastReceivedAt);
        if (a.LastReceivedAt is null)
            return new(key, name, HealthState.Off, "Todavía no llega ningún evento del PLC.", null);
        return new(key, name, HealthState.Ok, "Recibiendo eventos.", a.LastReceivedAt);
    }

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
