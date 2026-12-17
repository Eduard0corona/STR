namespace Str.Api.Security;

public enum SessionDecision { Keep, Touch, Expire }

/// <summary>
/// Cuándo vence una sesión (diseño de seguridad, «Sesiones»). Una persona: 30 minutos sin hacer nada y 12 horas como
/// máximo. Los refrescos automáticos del dashboard mandan BackgroundHeader y no cuentan como uso: si contaran, una pestaña
/// abierta nunca cerraría. Un dispositivo (estación de línea, pantalla fija) no vence por falta de uso, solo a los 30 días.
/// </summary>
public static class SessionRules
{
    public const string IssuedClaim = "str:issued";
    public const string LastActivityClaim = "str:last";
    public const string BackgroundHeader = "X-STR-Background";

    public static readonly TimeSpan PersonIdle = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan PersonMaximum = TimeSpan.FromHours(12);
    public static readonly TimeSpan DeviceMaximum = TimeSpan.FromDays(30);

    /// <summary>
    /// Acorta la inactividad de una persona, para probar el cierre sin esperar 30 minutos. Solo acorta: un valor mayor
    /// se ignora, para que la configuración no pueda dejar sesiones abiertas más tiempo del diseño.
    /// </summary>
    public const string IdleMinutesKey = "Auth:PersonIdleMinutes";

    public static TimeSpan IdleFrom(IConfiguration config) =>
        config.GetValue<double?>(IdleMinutesKey) is { } m && m > 0 && m < PersonIdle.TotalMinutes
            ? TimeSpan.FromMinutes(m)
            : PersonIdle;

    public static SessionDecision Evaluate(
        DateTimeOffset issued, DateTimeOffset lastActivity, DateTimeOffset now, bool background, bool device,
        TimeSpan? personIdle = null)
    {
        if (now - issued >= (device ? DeviceMaximum : PersonMaximum)) return SessionDecision.Expire;
        if (!device && now - lastActivity >= (personIdle ?? PersonIdle)) return SessionDecision.Expire;
        return background ? SessionDecision.Keep : SessionDecision.Touch;
    }
}
