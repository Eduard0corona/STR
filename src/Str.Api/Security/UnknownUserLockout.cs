using System.Collections.Concurrent;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Str.Api.Security;

/// <summary>
/// El bloqueo de Identity para un nombre que no es de un usuario activo (no existe, o está desactivado). Un usuario real se
/// bloquea tras 5 intentos fallidos y contesta 423 «Demasiados intentos fallidos» durante 15 minutos; si un nombre
/// desconocido contestara siempre 401, bastaría con 5 intentos para saber qué usuarios existen. Aquí el nombre desconocido
/// se bloquea igual, con las mismas cuentas de Identity (IdentityOptions.Lockout). Vive en memoria: un reinicio lo borra,
/// como no borra el de un usuario real, pero tampoco eso dice qué nombres existen.
/// </summary>
public sealed class UnknownUserLockout(IOptions<IdentityOptions> identity, TimeProvider time)
{
    /// <summary>Cuántos nombres sigue a la vez: un barrido de nombres no puede llenar la memoria.</summary>
    public const int MaxTracked = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _names = new(StringComparer.Ordinal);

    private sealed record Entry(int Failures, DateTimeOffset? LockedUntil, DateTimeOffset LastSeen);

    private static string Key(string userName) => userName.Trim().ToUpperInvariant();

    /// <summary>Hasta cuándo está bloqueado el nombre, o null si no lo está.</summary>
    public DateTimeOffset? LockedUntil(string userName)
    {
        var now = time.GetUtcNow();
        return _names.TryGetValue(Key(userName), out var e) && e.LockedUntil > now ? e.LockedUntil : null;
    }

    /// <summary>Cuenta un intento fallido. Devuelve hasta cuándo queda bloqueado si con este se bloquea, o null.</summary>
    public DateTimeOffset? Failed(string userName)
    {
        var lockout = identity.Value.Lockout;
        var now = time.GetUtcNow();
        var key = Key(userName);
        if (!_names.ContainsKey(key) && _names.Count >= MaxTracked) Forget(now - lockout.DefaultLockoutTimeSpan);
        if (!_names.ContainsKey(key) && _names.Count >= MaxTracked) return null;

        var entry = _names.AddOrUpdate(key,
            _ => Next(new Entry(0, null, now), lockout, now),
            (_, e) => Next(e.LockedUntil is { } until && until <= now ? new Entry(0, null, now) : e, lockout, now));
        return entry.LockedUntil > now ? entry.LockedUntil : null;
    }

    // Como Identity: al llegar al máximo se bloquea y la cuenta vuelve a cero.
    private static Entry Next(Entry e, LockoutOptions lockout, DateTimeOffset now) =>
        e.Failures + 1 >= lockout.MaxFailedAccessAttempts
            ? new Entry(0, now + lockout.DefaultLockoutTimeSpan, now)
            : e with { Failures = e.Failures + 1, LastSeen = now };

    private void Forget(DateTimeOffset before)
    {
        foreach (var (key, e) in _names)
            if (e.LastSeen < before && !(e.LockedUntil > before)) _names.TryRemove(key, out _);
    }
}
