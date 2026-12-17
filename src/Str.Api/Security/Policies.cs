namespace Str.Api.Security;

/// <summary>Qué puede hacer cada rol: una política por fila de la tabla de permisos del diseño.</summary>
public static class Policies
{
    public const string ViewOperation = nameof(ViewOperation);
    public const string ReviewBins = nameof(ReviewBins);
    public const string RegisterLots = nameof(RegisterLots);
    public const string Trace = nameof(Trace);
    public const string Health = nameof(Health);
    public const string Technical = nameof(Technical);
    public const string Simulator = nameof(Simulator);
    public const string Administer = nameof(Administer);
    public const string Audit = nameof(Audit);

    /// <summary>Los roles de cada política. Los dispositivos (estación y pantalla fija) se suman en su fase.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> RolesOf = new Dictionary<string, string[]>
    {
        [ViewOperation] = [.. Roles.All],
        [ReviewBins] = [Roles.Operador, Roles.Supervisor],
        [RegisterLots] = [Roles.Supervisor],
        [Trace] = [Roles.Supervisor, Roles.Calidad, Roles.Duenos, Roles.Soporte, Roles.Admin],
        [Health] = [Roles.Supervisor, Roles.Soporte, Roles.Admin],
        [Technical] = [Roles.Soporte, Roles.Admin],
        [Simulator] = [Roles.Soporte, Roles.Admin],
        [Administer] = [Roles.Admin],
        [Audit] = [Roles.Calidad, Roles.Duenos, Roles.Admin],
    };
}
