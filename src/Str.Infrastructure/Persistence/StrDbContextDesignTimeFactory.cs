using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Str.Infrastructure.Persistence;

/// <summary>
/// Crea el contexto para dotnet ef (migraciones, script y bundle) sin arrancar la API. Así esas herramientas no
/// dependen de la configuración del Sizer ni del resto de la composición. Crear una migración o un script no se
/// conecta a la base. Los comandos que sí se conectan toman la cadena de --connection (bundle) o de la variable
/// ConnectionStrings__Str (migrations remove, database update); aquí no va ninguna credencial.
/// </summary>
public sealed class StrDbContextDesignTimeFactory : IDesignTimeDbContextFactory<StrDbContext>
{
    public StrDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<StrDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__Str") ?? "Host=localhost;Database=str")
            .Options);
}
