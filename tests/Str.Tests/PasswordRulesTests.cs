using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Str.Api.Security;
using Str.Infrastructure.Identity;
using Str.Infrastructure.Persistence;

namespace Str.Tests;

/// <summary>
/// Las contraseñas: largas (12 o más), sin reglas de composición, sin las comunes, y bloqueo tras 5 intentos.
/// Con un mínimo de 12, casi ninguna de la lista pesa sola; por eso también se mira la palabra sin los números o
/// símbolos del final («password1234»).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PasswordRulesTests(PostgresFixture pg) : IAsyncLifetime
{
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await pg.ResetAsync();
        var services = new ServiceCollection()
            .AddLogging()
            .AddDbContext<StrDbContext>(o => o.UseNpgsql(pg.ConnectionString));
        services.AddStrIdentity();
        _services = services.BuildServiceProvider();
    }

    public async Task DisposeAsync() => await _services.DisposeAsync();

    private async Task<IdentityResult> Create(string userName, string password)
    {
        await using var scope = _services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
        return await users.CreateAsync(new StrUser { UserName = userName, DisplayName = userName }, password);
    }

    [Fact]
    public async Task Eleven_characters_is_too_short()
    {
        var result = await Create("ana", "caballoverd");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Description.Contains("12 caracteres"));
    }

    [Fact]
    public async Task Twelve_characters_without_digits_or_symbols_is_enough() =>
        Assert.True((await Create("ana", "caballoverde")).Succeeded);

    [Theory]
    [InlineData("unbelievable")]
    [InlineData("password1234")]
    [InlineData("Qwertyuiop12!")]
    public async Task A_common_password_is_rejected(string password)
    {
        var result = await Create("luis", password);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Description.Contains("muy común"));
    }

    [Fact]
    public async Task A_password_with_the_user_name_is_rejected()
    {
        var result = await Create("ana.lopez", "ana.lopez2026!");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Description.Contains("nombre de usuario"));
    }

    [Fact]
    public async Task One_repeated_character_is_rejected() =>
        Assert.False((await Create("ana", "aaaaaaaaaaaaaaa")).Succeeded);

    [Fact]
    public async Task Five_wrong_passwords_lock_for_15_minutes()
    {
        Assert.True((await Create("pedro", "caballo-verde-lima")).Succeeded);
        await using var scope = _services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
        var user = (await users.FindByNameAsync("pedro"))!;

        for (var i = 0; i < 4; i++) await users.AccessFailedAsync(user);
        Assert.False(await users.IsLockedOutAsync(user));
        await users.AccessFailedAsync(user);

        Assert.True(await users.IsLockedOutAsync(user));
        var until = await users.GetLockoutEndDateAsync(user);
        Assert.InRange(until!.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
    }
}
