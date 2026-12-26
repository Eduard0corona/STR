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
        return (new UnknownUserLockout(Options.Create(options), new UpperInvariantLookupNormalizer(), time), time);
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
    public void With_the_table_full_a_new_name_still_locks_and_the_oldest_unlocked_one_leaves()
    {
        // Si con la tabla llena un nombre nuevo no se contara, contestaría 401 para siempre y un usuario real 423.
        var (lockout, time) = Create();
        for (var i = 0; i < 5; i++) lockout.Failed("bloqueado");
        time.Advance(TimeSpan.FromSeconds(1));
        lockout.Failed("el-mas-viejo");
        time.Advance(TimeSpan.FromSeconds(1));
        for (var i = 2; i < UnknownUserLockout.MaxTracked; i++) lockout.Failed($"relleno-{i}");
        time.Advance(TimeSpan.FromSeconds(1));

        for (var i = 0; i < 4; i++) Assert.Null(lockout.Failed("nuevo"));
        Assert.Equal(time.GetUtcNow().AddMinutes(15), lockout.Failed("nuevo"));

        // Salió un nombre sin bloqueo: el bloqueado sigue bloqueado, aunque se vio antes que todos.
        Assert.NotNull(lockout.LockedUntil("bloqueado"));
        for (var i = 0; i < 4; i++) Assert.Null(lockout.Failed("el-mas-viejo"));
    }

    [Fact]
    public void A_name_keeps_its_failures_while_it_fits_like_a_real_user()
    {
        // Identity no olvida los intentos fallidos de un usuario real con el tiempo: un nombre desconocido tampoco, mientras
        // quepa en la tabla. Si los olvidara, cuatro intentos, una hora de espera y uno más dirían cuál es cuál.
        var (lockout, time) = Create();
        for (var i = 0; i < 4; i++) lockout.Failed("nadie");

        time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(time.GetUtcNow().AddMinutes(15), lockout.Failed("nadie"));
    }

    [Fact]
    public void Two_ways_of_writing_the_same_name_count_together_as_identity_finds_them()
    {
        // Identity normaliza con NFC antes de pasar a mayúsculas: el signo Kelvin (U+212A) y la «K» son el mismo usuario.
        // Si aquí contaran aparte, cuatro intentos con una forma y el quinto con la otra dirían si el usuario existe.
        var (lockout, time) = Create();
        for (var i = 0; i < 4; i++) lockout.Failed("kevin");

        Assert.Equal(time.GetUtcNow().AddMinutes(15), lockout.Failed("\u212Aevin"));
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
