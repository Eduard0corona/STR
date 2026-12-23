namespace Str.Api.Security;

/// <summary>Los roles de las personas (diseño de seguridad, tabla de permisos). Un usuario puede tener varios.</summary>
public static class Roles
{
    public const string Operador = "Operador";
    public const string Supervisor = "Supervisor";
    public const string Calidad = "Calidad";
    public const string Duenos = "Duenos";
    public const string Soporte = "Soporte";
    public const string Admin = "Admin";

    public static readonly IReadOnlyList<string> All = [Operador, Supervisor, Calidad, Duenos, Soporte, Admin];
}
