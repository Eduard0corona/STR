using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Str.Api;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>
/// La composición de Program.cs, armada en Development como con dotnet run. Ahí ASP.NET Core valida al construir los
/// servicios que ningún singleton tome un servicio scoped; en Production, como corren STR en planta y los hosts de las
/// demás pruebas, no lo hace. Así se coló UnknownUserLockout con el ILookupNormalizer de Identity: arrancaba en planta y
/// en las pruebas, y no en desarrollo.
/// </summary>
public sealed class StrCompositionTests
{
    [Fact]
    public void The_whole_composition_builds_in_development_where_aspnet_validates_lifetimes()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            // Construir no conecta: estos valores solo cumplen lo que la composición exige al arrancar.
            ["ConnectionStrings:Str"] = "Host=127.0.0.1;Port=1;Database=str;Username=str;Password=str",
            ["Sizer:BaseUrl"] = "http://127.0.0.1:1/",
        });
        builder.AddStrServices(builder.Configuration.GetConnectionString("Str")!);

        // Lanza si un singleton toma un servicio scoped (ValidateScopes y ValidateOnBuild, encendidos en Development).
        using var app = builder.Build();

        Assert.NotNull(app.Services.GetRequiredService<UnknownUserLockout>());
    }
}
