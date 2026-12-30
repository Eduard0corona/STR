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
    /// <summary>
    /// Cuántos nombres sigue a la vez: un barrido de nombres no puede llenar la memoria. Con la tabla llena sale el nombre
    /// visto hace más tiempo. Mientras quepa, un nombre no se olvida, como Identity no olvida los intentos fallidos de un
    /// usuario real hasta que entra o se bloquea.
    /// </summary>
    public const int MaxTracked = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _names = new(StringComparer.Ordinal);

    private sealed record Entry(int Failures, DateTimeOffset? LockedUntil, DateTimeOffset LastSeen);

    // El nombre llega ya normalizado (UserManager.NormalizeName, NFC y mayúsculas), con la misma clave con la que Identity
    // busca al usuario: si fuera otra, dos formas de escribir el mismo nombre (una «K» y el signo Kelvin, U+212A)
    // contarían juntas para un usuario real y por separado aquí. Lo normaliza quien llama porque ILookupNormalizer es
    // scoped y esta clase es singleton: en Development, tomarlo aquí impedía arrancar la API.
    private static string Key(string normalizedName) => normalizedName;

    /// <summary>Hasta cuándo está bloqueado el nombre (ya normalizado), o null si no lo está.</summary>
    public DateTimeOffset? LockedUntil(string normalizedName)
    {
        var now = time.GetUtcNow();
        return _names.TryGetValue(Key(normalizedName), out var e) && e.LockedUntil > now ? e.LockedUntil : null;
    }

    /// <summary>
    /// Cuenta un intento fallido del nombre (ya normalizado). Devuelve hasta cuándo queda bloqueado si con este se bloquea,
    /// o null.
    /// </summary>
    public DateTimeOffset? Failed(string normalizedName)
    {
        var lockout = identity.Value.Lockout;
        var now = time.GetUtcNow();
        var key = Key(normalizedName);
        // Con la tabla llena, el nombre nuevo entra igual y sale el visto hace más tiempo. Si no se contara, contestaría
        // 401 para siempre y un usuario real 423: bastaría llenar la tabla con nombres inventados para volver a saber qué
        // usuarios existen.
        while (!_names.ContainsKey(key) && _names.Count >= MaxTracked && EvictOldest(now)) { }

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

    // Primero el más viejo de los que no están bloqueados: soltar un bloqueo antes de tiempo también se notaría.
    private bool EvictOldest(DateTimeOffset now)
    {
        var oldest = _names.Where(n => !(n.Value.LockedUntil > now)).DefaultIfEmpty().MinBy(n => n.Value?.LastSeen);
        if (oldest.Key is null) oldest = _names.MinBy(n => n.Value.LastSeen);
        return oldest.Key is not null && _names.TryRemove(oldest.Key, out _);
    }
}
