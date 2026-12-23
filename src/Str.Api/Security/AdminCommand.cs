using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Persistence;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Identity;

namespace Str.Api.Security;

/// <summary>
/// «Str.Api admin crear|restablecer», que corre deploy/admin.sh como root en el servidor. Crea el primer administrador
/// o le pone contraseña nueva a uno que la olvidó. Quien es root en el servidor ya tiene la base: esto no abre nada
/// nuevo. La contraseña se pide sin eco y nunca va en un argumento (quedaría en el historial y en la lista de procesos).
/// </summary>
public static class AdminCommand
{
    private const string Usage = """
        Uso, como root en el servidor:
          sudo /opt/str/deploy/admin.sh crear <usuario> [nombre visible]   crea un administrador
          sudo /opt/str/deploy/admin.sh restablecer <usuario>              contraseña nueva, desbloqueo, activo y Admin
        """;

    /// <summary>Desde Program.cs: solo la base y los usuarios, sin levantar el servidor.</summary>
    public static async Task<int> RunFromProgramAsync(string[] args, string connectionString)
    {
        var services = new ServiceCollection().AddLogging().AddDbContext<StrDbContext>(o => o.UseNpgsql(connectionString));
        services.AddStrIdentity();
        services.AddScoped<AuditLog>();
        await using var provider = services.BuildServiceProvider();
        return await RunAsync(args, provider, Console.In, Console.Out);
    }

    public static async Task<int> RunAsync(string[] args, IServiceProvider services, TextReader input, TextWriter output)
    {
        if (args.Length < 2 || args[0] is not ("crear" or "restablecer"))
        {
            await output.WriteLineAsync(Usage);
            return 2;
        }
        var userName = args[1].Trim();
        var displayName = args.Length > 2 ? args[2].Trim() : userName;
        if (userName.Length is 0 or > StrUser.MaxUserName || displayName.Length > StrUser.MaxDisplayName)
        {
            await output.WriteLineAsync($"El usuario lleva de 1 a {StrUser.MaxUserName} caracteres y el nombre visible a lo más " +
                $"{StrUser.MaxDisplayName}. No se cambió nada.");
            return 2;
        }
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<StrUser>>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        var existing = await users.FindByNameAsync(userName);

        if (args[0] == "crear" && existing is not null)
        {
            await output.WriteLineAsync($"El usuario «{userName}» ya existe; usa «restablecer» para darle otra contraseña.");
            return 1;
        }
        if (args[0] == "restablecer" && existing is null)
        {
            await output.WriteLineAsync($"No existe el usuario «{userName}».");
            return 1;
        }

        var password = await ReadSecretAsync("Contraseña (12 caracteres o más): ", input, output);
        var again = await ReadSecretAsync("Repítela: ", input, output);
        if (password != again)
        {
            await output.WriteLineAsync("Las contraseñas no coinciden. No se cambió nada.");
            return 1;
        }

        // Todo o nada: un usuario creado sin su rol, o una contraseña cambiada sin desbloqueo, dejaría a medias la única
        // forma de entrar.
        var db = scope.ServiceProvider.GetRequiredService<StrDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        IdentityResult result;
        if (existing is null)
        {
            var user = new StrUser { UserName = userName, DisplayName = displayName };
            result = await users.CreateAsync(user, password);
            if (result.Succeeded)
            {
                await EnsureRoleAsync(scope.ServiceProvider, Roles.Admin);
                result = await users.AddToRoleAsync(user, Roles.Admin);
            }
            if (result.Succeeded)
                audit.Add(new AuditEvent(AuditActions.UserCreated, "ok", UserName: "(servidor)",
                    Target: userName, Detail: "administrador creado desde el servidor"));
        }
        else
        {
            // Primero validar la nueva: si no pasa, la de antes sigue.
            result = await ValidateAsync(users, existing, password);
            if (result.Succeeded)
            {
                await users.RemovePasswordAsync(existing);
                result = await users.AddPasswordAsync(existing, password);
            }
            if (result.Succeeded)
            {
                // Es la forma de recuperar la administración: el usuario queda activo y con el rol Admin, aunque alguien
                // lo hubiera desactivado o se lo hubiera quitado.
                await users.SetLockoutEndDateAsync(existing, null);
                await users.ResetAccessFailedCountAsync(existing);
                existing.MustChangePassword = false;
                existing.IsActive = true;
                result = await users.UpdateAsync(existing);
            }
            if (result.Succeeded && !await users.IsInRoleAsync(existing, Roles.Admin))
            {
                await EnsureRoleAsync(scope.ServiceProvider, Roles.Admin);
                result = await users.AddToRoleAsync(existing, Roles.Admin);
            }
            if (result.Succeeded)
                audit.Add(new AuditEvent(AuditActions.UserPasswordReset, "ok", UserName: "(servidor)",
                    Target: userName, Detail: "contraseña restablecida desde el servidor; activo y con rol Admin"));
        }

        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) await output.WriteLineAsync(e.Description);
            await output.WriteLineAsync("No se cambió nada.");
            return 1;
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await output.WriteLineAsync($"Listo: «{userName}» puede iniciar sesión en el dashboard.");
        return 0;
    }

    private static async Task<IdentityResult> ValidateAsync(UserManager<StrUser> users, StrUser user, string password)
    {
        var errors = new List<IdentityError>();
        foreach (var v in users.PasswordValidators)
        {
            var r = await v.ValidateAsync(users, user, password);
            if (!r.Succeeded) errors.AddRange(r.Errors);
        }
        return errors.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
    }

    private static async Task EnsureRoleAsync(IServiceProvider services, string role)
    {
        var roles = services.GetRequiredService<RoleManager<IdentityRole<long>>>();
        if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole<long>(role));
    }

    /// <summary>Desde la terminal, sin eco; desde una entrada redirigida (pruebas, scripts), una línea.</summary>
    private static async Task<string> ReadSecretAsync(string prompt, TextReader input, TextWriter output)
    {
        await output.WriteAsync(prompt);
        if (!ReferenceEquals(input, Console.In) || Console.IsInputRedirected)
        {
            var line = await input.ReadLineAsync() ?? "";
            await output.WriteLineAsync();
            return line;
        }
        var secret = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (secret.Length > 0) secret.Length--; continue; }
            if (!char.IsControl(key.KeyChar)) secret.Append(key.KeyChar);
        }
        await output.WriteLineAsync();
        return secret.ToString();
    }
}
