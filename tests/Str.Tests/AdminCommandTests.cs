using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Str.Api.Security;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Identity;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// El primer administrador, y uno que olvidó su contraseña, se crean desde el servidor (deploy/admin.sh): quien es root
/// ahí ya tiene la base, así que esto no abre nada nuevo. La contraseña nunca sale en la pantalla ni en un argumento.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AdminCommandTests(PostgresFixture pg) : IAsyncLifetime
{
    private const string Pw = "frase-larga-del-jefe";
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        var s = new ServiceCollection().AddLogging().AddDbContext<StrDbContext>(o => o.UseNpgsql(pg.ConnectionString));
        s.AddStrIdentity();
        s.AddScoped<AuditLog>();
        _services = s.BuildServiceProvider();
    }

    public async Task DisposeAsync() => await _services.DisposeAsync();

    private async Task<(int Code, string Output)> Run(string input, params string[] args)
    {
        var output = new StringWriter();
        var code = await AdminCommand.RunAsync(args, _services, new StringReader(input), output);
        return (code, output.ToString());
    }

    private async Task<StrUser?> Find(string userName)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>().FindByNameAsync(userName);
    }

    [Fact]
    public async Task Create_makes_an_active_admin()
    {
        var (code, output) = await Run($"{Pw}\n{Pw}\n", "crear", "admin", "Administración");

        Assert.True(code == 0, output);
        await using var scope = _services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
        var user = (await users.FindByNameAsync("admin"))!;
        Assert.True(user.IsActive);
        Assert.False(user.MustChangePassword);
        Assert.Equal("Administración", user.DisplayName);
        Assert.Equal([Roles.Admin], await users.GetRolesAsync(user));
        Assert.True(await users.CheckPasswordAsync(user, Pw));
        Assert.Contains("Listo", output);
        await using var db = pg.CreateContext();
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "user-created" && a.Target == "admin"));
    }

    [Fact]
    public async Task A_display_name_that_does_not_fit_changes_nothing()
    {
        var (code, output) = await Run($"{Pw}\n{Pw}\n", "crear", "admin", new string('n', 101));

        // Antes fallaba con una excepción de la base al guardar.
        Assert.Equal(2, code);
        Assert.Contains("No se cambió nada", output);
        Assert.Null(await Find("admin"));
    }

    [Fact]
    public async Task Mismatched_passwords_fail_without_creating()
    {
        var (code, output) = await Run($"{Pw}\notra-frase-distinta\n", "crear", "admin");

        Assert.Equal(1, code);
        Assert.Contains("no coinciden", output);
        Assert.Null(await Find("admin"));
    }

    [Fact]
    public async Task A_weak_password_fails_with_the_reason()
    {
        var (code, output) = await Run("corta\ncorta\n", "crear", "admin");

        Assert.Equal(1, code);
        Assert.Contains("12 caracteres", output);
        Assert.Null(await Find("admin"));
    }

    [Fact]
    public async Task An_existing_user_is_not_overwritten()
    {
        await Run($"{Pw}\n{Pw}\n", "crear", "admin");

        var (code, output) = await Run("otra-frase-larga-x\notra-frase-larga-x\n", "crear", "admin");

        Assert.Equal(1, code);
        Assert.Contains("ya existe; usa «restablecer»", output);
        await using var scope = _services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
        Assert.True(await users.CheckPasswordAsync((await users.FindByNameAsync("admin"))!, Pw));
    }

    [Fact]
    public async Task Reset_sets_a_new_password_and_unlocks()
    {
        await Run($"{Pw}\n{Pw}\n", "crear", "admin");
        await using (var scope = _services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
            var user = (await users.FindByNameAsync("admin"))!;
            for (var i = 0; i < 5; i++) await users.AccessFailedAsync(user);
            Assert.True(await users.IsLockedOutAsync(user));
        }

        var (code, _) = await Run("otra-frase-larga-x\notra-frase-larga-x\n", "restablecer", "admin");

        Assert.Equal(0, code);
        await using var check = _services.CreateAsyncScope();
        var um = check.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
        var admin = (await um.FindByNameAsync("admin"))!;
        Assert.False(await um.IsLockedOutAsync(admin));
        Assert.True(await um.CheckPasswordAsync(admin, "otra-frase-larga-x"));
    }

    [Fact]
    public async Task Reset_brings_back_a_deactivated_admin_without_the_role()
    {
        await Run($"{Pw}\n{Pw}\n", "crear", "admin");
        await using (var scope = _services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
            var user = (await users.FindByNameAsync("admin"))!;
            await users.RemoveFromRoleAsync(user, Roles.Admin);
            user.IsActive = false;
            await users.UpdateAsync(user);
        }

        var (code, _) = await Run("otra-frase-larga-x\notra-frase-larga-x\n", "restablecer", "admin");

        Assert.Equal(0, code);
        await using var check = _services.CreateAsyncScope();
        var um = check.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
        var admin = (await um.FindByNameAsync("admin"))!;
        Assert.True(admin.IsActive);
        Assert.True(await um.IsInRoleAsync(admin, Roles.Admin));
    }

    [Fact]
    public async Task Bad_usage_exits_with_2()
    {
        Assert.Equal(2, (await Run("", "borrar", "admin")).Code);
        Assert.Equal(2, (await Run("")).Code);
    }

    [Fact]
    public async Task The_password_never_reaches_the_output()
    {
        var (_, output) = await Run($"{Pw}\n{Pw}\n", "crear", "admin");

        Assert.DoesNotContain(Pw, output);
    }
}
