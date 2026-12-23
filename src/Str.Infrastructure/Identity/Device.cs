namespace Str.Infrastructure.Identity;

/// <summary>
/// Una pantalla de la planta registrada por un administrador (fase 3 de seguridad, ADR 0024): la PC o el monitor de la
/// línea que muestra Operación o la salud sin que nadie inicie sesión. No hace cambios: no hay botones que apretar. No
/// se borra: se revoca, para que la bitácora siga diciendo qué pantalla fue.
/// </summary>
public sealed class Device
{
    public const int MaxName = 100;

    /// <summary>Lo que puede mostrar una pantalla. Ninguna ve Trazabilidad, Técnico, Usuarios ni Bitácora.</summary>
    public const string ViewOperation = "operacion";
    public const string ViewHealth = "salud";
    public static readonly IReadOnlyList<string> AllViews = [ViewOperation, ViewHealth];

    private Device() { }

    public Device(string name, string[] views, string createdBy, DateTimeOffset now)
    {
        Name = name;
        Views = views;
        CreatedBy = createdBy;
        CreatedAt = now;
    }

    public long Id { get; private set; }
    public string Name { get; private set; } = "";
    public string[] Views { get; private set; } = [];
    public string CreatedBy { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? RevokedBy { get; private set; }

    public bool IsRevoked => RevokedAt is not null;

    public void Revoke(string by, DateTimeOffset now)
    {
        if (IsRevoked) return;
        RevokedAt = now;
        RevokedBy = by;
    }
}
