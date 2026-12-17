using Microsoft.Extensions.Configuration;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>
/// Cuándo vence una sesión. Una persona: 30 minutos sin hacer nada y 12 horas como máximo. Los refrescos automáticos del
/// dashboard (estado cada 15 s, SignalR) no cuentan como uso: si contaran, una pestaña abierta nunca cerraría sesión.
/// </summary>
public sealed class SessionRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_person_idle_for_30_minutes_expires() =>
        Assert.Equal(SessionDecision.Expire,
            SessionRules.Evaluate(Now.AddHours(-1), Now.AddMinutes(-30), Now, background: false, device: false));

    [Fact]
    public void Background_requests_do_not_touch_the_session() =>
        Assert.Equal(SessionDecision.Keep,
            SessionRules.Evaluate(Now.AddHours(-1), Now.AddMinutes(-29), Now, background: true, device: false));

    [Fact]
    public void A_background_request_after_30_idle_minutes_expires() =>
        Assert.Equal(SessionDecision.Expire,
            SessionRules.Evaluate(Now.AddHours(-1), Now.AddMinutes(-31), Now, background: true, device: false));

    [Fact]
    public void A_person_action_touches_the_session() =>
        Assert.Equal(SessionDecision.Touch,
            SessionRules.Evaluate(Now.AddHours(-1), Now.AddMinutes(-10), Now, background: false, device: false));

    [Fact]
    public void Twelve_hours_is_the_limit_even_with_activity() =>
        Assert.Equal(SessionDecision.Expire,
            SessionRules.Evaluate(Now.AddHours(-12), Now, Now, background: false, device: false));

    [Fact]
    public void A_device_session_does_not_expire_for_idleness()
    {
        Assert.Equal(SessionDecision.Keep,
            SessionRules.Evaluate(Now.AddDays(-1), Now.AddHours(-2), Now, background: true, device: true));
        Assert.Equal(SessionDecision.Expire,
            SessionRules.Evaluate(Now.AddDays(-30), Now, Now, background: false, device: true));
    }

    [Fact]
    public void Configuration_can_shorten_the_idle_limit_but_never_lengthen_it()
    {
        static TimeSpan Idle(string? minutes) => SessionRules.IdleFrom(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [SessionRules.IdleMinutesKey] = minutes }).Build());

        Assert.Equal(TimeSpan.FromMinutes(1), Idle("1"));
        Assert.Equal(SessionRules.PersonIdle, Idle("600"));
        Assert.Equal(SessionRules.PersonIdle, Idle("0"));
        Assert.Equal(SessionRules.PersonIdle, Idle(null));
        Assert.Equal(SessionDecision.Expire,
            SessionRules.Evaluate(Now.AddMinutes(-5), Now.AddMinutes(-2), Now, background: false, device: false, TimeSpan.FromMinutes(1)));
    }
}
