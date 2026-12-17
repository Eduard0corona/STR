namespace Str.Infrastructure.Audit;

/// <summary>Una fila de la bitácora. Solo se insertan: un trigger de la base rechaza UPDATE y DELETE.</summary>
public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public string? UserName { get; set; }
    public string? Device { get; set; }
    public string Action { get; set; } = "";
    public string? Target { get; set; }
    public string Result { get; set; } = "";
    public string? Ip { get; set; }
    public string? Detail { get; set; }
}

/// <summary>Qué se anota. Result es "ok", "fail" o "denied".</summary>
public sealed record AuditEvent(
    string Action, string Result, string? UserName = null, string? Device = null, string? Target = null,
    string? Ip = null, string? Detail = null);

public static class AuditActions
{
    public const string Login = "login";
    public const string Logout = "logout";
    public const string LoginFailed = "login-failed";
    public const string Locked = "locked";
    public const string PasswordChanged = "password-changed";
    public const string BinReleased = "bin-released";
    public const string BinRejected = "bin-rejected";
    public const string LotRegistered = "lot-registered";
    public const string UserCreated = "user-created";
    public const string UserRolesChanged = "user-roles-changed";
    public const string UserPasswordReset = "user-password-reset";
    public const string UserDeactivated = "user-deactivated";
    public const string UserActivated = "user-activated";
    public const string PinSet = "pin-set";
    public const string PinFailed = "pin-failed";
    public const string PinLocked = "pin-locked";
    public const string DeviceCreated = "device-created";
    public const string DeviceRegistered = "device-registered";
    public const string DeviceRevoked = "device-revoked";
    public const string KeyCreated = "key-created";
    public const string KeyRevoked = "key-revoked";
    public const string EquipmentRejected = "equipment-rejected";
    public const string SimulatorStep = "simulator-step";
}
