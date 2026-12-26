using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>El bloqueo simulado de un nombre que no es de un usuario activo: las mismas cuentas que Identity.</summary>
public sealed class UnknownUserLockoutTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    private static (UnknownUserLockout Lockout, FakeTimeProvider Time) Create()
    {
        var time = new FakeTimeProvider(T0);
        var options = new IdentityOptions();
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        return (new UnknownUserLockout(Options.Create(options), time), time);
    }

    [Fact]
    public void The_fifth_failure_locks_for_15_minutes_and_then_counting_starts_over()
    {
        var (lockout, time) = Create();

        for (var i = 0; i < 4; i++) Assert.Null(lockout.Failed("nadie"));
        Assert.Equal(T0.AddMinutes(15), lockout.Failed("nadie"));
        Assert.Equal(T0.AddMinutes(15), lockout.LockedUntil(" NADIE "));

        time.Advance(TimeSpan.FromMinutes(15));
        Assert.Null(lockout.LockedUntil("nadie"));
        for (var i = 0; i < 4; i++) Assert.Null(lockout.Failed("nadie"));
        Assert.Equal(T0.AddMinutes(30), lockout.Failed("nadie"));
    }

    [Fact]
    public void Each_name_counts_on_its_own()
    {
        var (lockout, _) = Create();

        for (var i = 0; i < 4; i++) lockout.Failed("uno");
        Assert.Null(lockout.Failed("otro"));
        Assert.NotNull(lockout.Failed("uno"));
        Assert.Null(lockout.LockedUntil("otro"));
    }
}
