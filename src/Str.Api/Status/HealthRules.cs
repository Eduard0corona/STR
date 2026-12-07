using Str.Infrastructure.Queries;
using Str.Integrations.Sizer;

namespace Str.Api.Status;

/// <summary>Ok: todo bien. Warn: algo transitorio o en espera. Bad: requiere que alguien lo atienda. Off: apagado o sin datos.</summary>
public enum HealthState { Ok, Warn, Bad, Off }

public sealed record ComponentHealth(string Key, string Name, HealthState State, string Message, DateTimeOffset? LastActivityAt);

public sealed record SizerHealthInput(
    bool SubscribeOnStartup,
    string CallbackUrl,
    int ExpectedSubscriptions,
    SizerStatusSnapshot Status,
    SourceActivity Activity,
    DateTimeOffset RunStartedAt);

/// <summary>
/// Cómo se ve cada componente en el dashboard. Solo usa lo que STR ya sabe (su base y lo que registró de sus llamadas
/// al Sizer): calcular la salud nunca llama al Sizer, que atiende una petición a la vez. Del PLC solo se sabe cuándo
/// llegó su último evento: sin un latido (pregunta M1), una línea parada y un PLC sin comunicación se ven igual.
/// </summary>
public static class HealthRules
{
    public static ComponentHealth Sizer(SizerHealthInput i)
    {
        const string key = "sizer", name = "Sizer";
        var a = i.Activity;
        var subs = i.Status.Subscriptions;
        var lastCall = i.Status.LastCall;

        if (a.Abandoned > 0)
            return new(key, name, HealthState.Bad,
                $"{a.Abandoned} eventos del Sizer se abandonaron sin procesarse. Están en «Eventos que no se pudieron procesar».",
                a.LastReceivedAt);
        if (lastCall is { Ok: false })
            return new(key, name, HealthState.Bad,
                $"La última llamada al Sizer ({lastCall.Operation}) falló: {lastCall.Error}", lastCall.At);
        if (!i.SubscribeOnStartup)
            return new(key, name, HealthState.Off,
                "La suscripción está apagada (Sizer:SubscribeOnStartup): STR no recibe eventos del Sizer.", a.LastReceivedAt);

        var rejected = subs.Where(s => !s.Accepted).Select(s => s.EventName).ToList();
        if (rejected.Count > 0)
            return new(key, name, HealthState.Bad,
                $"El Sizer rechazó la suscripción a {string.Join(", ", rejected)}.", subs.Max(s => s.At));
        if (subs.Count < i.ExpectedSubscriptions)
            return new(key, name, HealthState.Warn,
                $"Suscribiéndose al Sizer: {subs.Count} de {i.ExpectedSubscriptions} eventos. Las llamadas van con una pausa entre una y otra.",
                subs.Count == 0 ? null : subs.Max(s => s.At));
        if (a.Retrying > 0)
            return new(key, name, HealthState.Warn, $"{a.Retrying} eventos del Sizer están reintentando.", a.LastReceivedAt);
        if (a.LastReceivedAt is null || a.LastReceivedAt < i.RunStartedAt)
            return new(key, name, HealthState.Warn,
                "Suscrito, pero no ha llegado ningún evento desde que STR arrancó. Si la línea está trabajando, revisa que " +
                $"la PC del Sizer alcance {i.CallbackUrl} (red y firewall).",
                a.LastReceivedAt);

        return new(key, name, HealthState.Ok, $"Suscrito a {subs.Count} eventos y recibiendo.", a.LastReceivedAt);
    }

    public static ComponentHealth Plc(SourceActivity a)
    {
        const string key = "plc", name = "PLC";
        if (a.Abandoned > 0)
            return new(key, name, HealthState.Bad,
                $"{a.Abandoned} eventos del PLC se abandonaron sin procesarse. Están en «Eventos que no se pudieron procesar».",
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

    public static ComponentHealth Database(string? error) => error is null
        ? new("database", "Base de datos", HealthState.Ok, "Responde.", null)
        : new("database", "Base de datos", HealthState.Bad, $"No responde: {error}", null);

    /// <summary>Lo que no se puede calcular sin la base: se muestra apagado, no como falla propia.</summary>
    public static ComponentHealth WithoutDatabase(string key, string name) =>
        new(key, name, HealthState.Off, "Sin datos: la base no responde.", null);
}
