using Microsoft.AspNetCore.Identity;

namespace Str.Infrastructure.Identity;

/// <summary>
/// Una persona que usa STR (diseño de seguridad, ADR 0022). Nunca se borra: se desactiva, para que la bitácora y los
/// bins que liberó sigan apuntando a alguien.
/// </summary>
public sealed class StrUser : IdentityUser<long>
{
    /// <summary>Los largos de las columnas: lo que no cabe se rechaza con su mensaje antes de guardar.</summary>
    public const int MaxDisplayName = 100;
    public const int MaxUserName = 256;

    public string DisplayName { get; set; } = "";
    public bool IsActive { get; set; } = true;

    /// <summary>La contraseña la puso el administrador: hay que cambiarla antes de usar STR.</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>El PIN de 6 dígitos para liberar desde la estación de línea, con hash como una contraseña.</summary>
    public string? PinHash { get; set; }

    public int PinFailedCount { get; set; }
    public DateTimeOffset? PinLockoutEnd { get; set; }
}
