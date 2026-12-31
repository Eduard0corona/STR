using Str.Infrastructure.Identity;

namespace Str.Api.Security;

/// <summary>Qué puede hacer cada rol: una política por fila de la tabla de permisos del diseño.</summary>
public static class Policies
{
    public const string ViewOperation = nameof(ViewOperation);
    public const string RegisterLots = nameof(RegisterLots);
    public const string Trace = nameof(Trace);
    public const string Health = nameof(Health);
    public const string Technical = nameof(Technical);
    public const string Simulator = nameof(Simulator);
    public const string Administer = nameof(Administer);
    public const string Audit = nameof(Audit);
    public const string ChooseTheme = nameof(ChooseTheme);
    public const string Summary = nameof(Summary);

    /// <summary>
    /// Los roles de cada política. Una pantalla registrada entra con un rol por vista (DeviceClaims.RoleFor): Operación
    /// y la salud sin configuración. Nada más, y nada que cambie algo.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> RolesOf = new Dictionary<string, string[]>
    {
        [ViewOperation] = [.. Roles.All, DeviceClaims.RoleFor(Device.ViewOperation)],
        [RegisterLots] = [Roles.Supervisor],
        [Trace] = [Roles.Supervisor, Roles.Calidad, Roles.Duenos, Roles.Soporte, Roles.Admin],
        [Health] = [Roles.Supervisor, Roles.Soporte, Roles.Admin, DeviceClaims.RoleFor(Device.ViewHealth)],
        [Technical] = [Roles.Soporte, Roles.Admin],
        [Simulator] = [Roles.Soporte, Roles.Admin],
        [Administer] = [Roles.Admin],
        [Audit] = [Roles.Calidad, Roles.Duenos, Roles.Admin],
        // Lo único que cambia un dueño. Un administrador que lo necesite se da el rol Dueños.
        [ChooseTheme] = [Roles.Duenos],
        [Summary] = [Roles.Duenos],
    };
}
