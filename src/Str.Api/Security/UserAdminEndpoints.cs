using Str.Api.Hubs;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Identity;
using Str.Infrastructure.Persistence;

namespace Str.Api.Security;

public sealed record UserRow(long Id, string UserName, string DisplayName, string[] Roles, bool IsActive, bool HasPin,
    DateTimeOffset? LockedUntil);
public sealed record CreateUserRequest(string? UserName, string? DisplayName, string[]? Roles, string? TemporaryPassword);
public sealed record RolesRequest(string[]? Roles);
public sealed record TemporaryPasswordRequest(string? TemporaryPassword);

/// <summary>
/// Administración de usuarios. Nada se borra: un usuario se desactiva y su historial en la bitácora sigue diciendo quién
/// fue. Siempre queda al menos un administrador activo, para que nadie deje a STR sin quien lo administre.
/// </summary>
public static class UserAdminEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/admin/users").RequireAuthorization(Policies.Administer);
        group.MapGet("", ListAsync);
        group.MapPost("", CreateAsync);
        group.MapPut("/{id:long}/roles", SetRolesAsync);
        group.MapPost("/{id:long}/password", ResetPasswordAsync);
        group.MapPost("/{id:long}/deactivate", (long id, HttpContext http, HubSessions hubs, UserManager<StrUser> users,
            StrDbContext db, AuditLog audit, CancellationToken ct) => SetActiveAsync(id, false, http, hubs, users, db, audit, ct));
        group.MapPost("/{id:long}/activate", (long id, HttpContext http, HubSessions hubs, UserManager<StrUser> users,
            StrDbContext db, AuditLog audit, CancellationToken ct) => SetActiveAsync(id, true, http, hubs, users, db, audit, ct));
    }

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
    private static string? Actor(HttpContext http) => http.User.Identity?.Name;

    private static IResult Errors(IdentityResult result) =>
        Results.BadRequest(new { errors = result.Errors.Select(e => e.Description).ToArray() });

    private static IResult Error(string message) => Results.BadRequest(new { errors = new[] { message } });

    /// <summary>Los roles pedidos, si todos existen y hay al menos uno; si no, el error para el administrador.</summary>
    private static (string[] Roles, string? Error) CheckRoles(string[]? requested)
    {
        var roles = (requested ?? []).Select(r => r?.Trim() ?? "").Where(r => r.Length > 0).Distinct().ToArray();
        if (roles.Length == 0) return (roles, "Elige al menos un rol.");
        var unknown = roles.Where(r => !Roles.All.Contains(r)).ToArray();
        return unknown.Length > 0 ? (roles, $"Rol desconocido: {string.Join(", ", unknown)}.") : (roles, null);
    }

    private static async Task<IResult> ListAsync(StrDbContext db, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var roles = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           select new { ur.UserId, r.Name }).ToListAsync(ct);
        var byUser = roles.ToLookup(x => x.UserId, x => x.Name!);
        var users = await db.Users.OrderBy(u => u.UserName).ToListAsync(ct);
        return Results.Ok(users.Select(u => new UserRow(u.Id, u.UserName!, u.DisplayName, [.. byUser[u.Id].Order()], u.IsActive,
            u.PinHash is not null, u.LockoutEnd > now ? u.LockoutEnd : null)));
    }

    private static async Task<IResult> CreateAsync(CreateUserRequest request, HttpContext http, UserManager<StrUser> users,
        RoleManager<IdentityRole<long>> roleManager, StrDbContext db, AuditLog audit, CancellationToken ct)
    {
        var userName = request.UserName?.Trim() ?? "";
        if (userName.Length == 0) return Error("Escribe el nombre de usuario.");
        if (userName.Length > StrUser.MaxUserName)
            return Error($"El nombre de usuario lleva a lo más {StrUser.MaxUserName} caracteres.");
        var (roles, error) = CheckRoles(request.Roles);
        if (error is not null) return Error(error);
        if (string.IsNullOrEmpty(request.TemporaryPassword)) return Error("Escribe una contraseña temporal.");

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? userName : request.DisplayName.Trim();
        // Más largo, PostgreSQL lo rechazaría al guardar y el administrador vería un 500 sin mensaje.
        if (displayName.Length > StrUser.MaxDisplayName)
            return Error($"El nombre visible lleva a lo más {StrUser.MaxDisplayName} caracteres.");
        var user = new StrUser { UserName = userName, DisplayName = displayName, MustChangePassword = true };
        // El usuario, sus roles y la entrada de la bitácora se guardan juntos o nada.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var role in roles)
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole<long>(role));
        var created = await users.CreateAsync(user, request.TemporaryPassword);
        if (!created.Succeeded) return Errors(created);
        var added = await users.AddToRolesAsync(user, roles);
        if (!added.Succeeded) return Errors(added);
        audit.Add(new AuditEvent(AuditActions.UserCreated, "ok", UserName: Actor(http), Target: user.UserName, Ip: Ip(http),
            Detail: $"roles: {string.Join(", ", roles)}"));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/admin/users/{user.Id}", new { user.Id });
    }

    /// <summary>¿Hay otro administrador activo además de este usuario?</summary>
    // Consulta la base y no las entidades: la validación de la sesión ya cargó al administrador que hace el request, y EF
    // devolvería esa entidad con el IsActive de antes del bloqueo. Así, dos administradores que se desactivan a la vez
    // se veían activos y quedaban cero.
    private static Task<bool> AnotherActiveAdminAsync(StrDbContext db, StrUser user, CancellationToken ct) =>
        (from u in db.Users
         join ur in db.UserRoles on u.Id equals ur.UserId
         join r in db.Roles on ur.RoleId equals r.Id
         where r.Name == Roles.Admin && u.IsActive && u.Id != user.Id
         select u.Id).AnyAsync(ct);

    /// <summary>
    /// Dentro de la transacción, antes de revisar si queda otro administrador: sin esto, dos administradores que se
    /// quitan el rol al mismo tiempo ven cada uno al otro y quedan cero. Se libera con el commit o el rollback.
    /// </summary>
    private static Task LockAdminsAsync(StrDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(4207221)", ct);

    private static IResult LastAdmin() =>
        Results.Conflict(new { error = "Es el único administrador activo: primero da el rol Admin a otro usuario." });

    private static async Task<IResult> SetRolesAsync(long id, RolesRequest request, HttpContext http, HubSessions hubs, UserManager<StrUser> users,
        RoleManager<IdentityRole<long>> roleManager, StrDbContext db, AuditLog audit, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (user is null) return Results.NotFound();
        var (roles, error) = CheckRoles(request.Roles);
        if (error is not null) return Error(error);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAdminsAsync(db, ct);
        // Con el bloqueo, otra vez: otro request (doble clic, otro administrador) pudo cambiarlo, y con su sello de antes
        // guardar fallaría por concurrencia aunque su cambio ya esté aplicado.
        await db.Entry(user).ReloadAsync(ct);
        var current = await users.GetRolesAsync(user);
        if (current.Contains(Roles.Admin) && !roles.Contains(Roles.Admin) && user.IsActive
            && !await AnotherActiveAdminAsync(db, user, ct))
            return LastAdmin();

        foreach (var role in roles)
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole<long>(role));
        var removed = await users.RemoveFromRolesAsync(user, current.Except(roles));
        if (!removed.Succeeded) return Errors(removed);
        var added = await users.AddToRolesAsync(user, roles.Except(current));
        if (!added.Succeeded) return Errors(added);
        // Las sesiones abiertas toman los roles nuevos en su siguiente request (AuthSetup.ValidateSessionAsync).
        await users.UpdateSecurityStampAsync(user);
        audit.Add(new AuditEvent(AuditActions.UserRolesChanged, "ok", UserName: Actor(http), Target: user.UserName, Ip: Ip(http),
            Detail: $"{string.Join(", ", current.Order())} → {string.Join(", ", roles.Order())}"));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // Después del commit: si se cerraran antes y el cambio fallara, el usuario perdería su conexión por nada.
        hubs.Close(user.Id);
        return Results.NoContent();
    }

    private static async Task<IResult> ResetPasswordAsync(long id, TemporaryPasswordRequest request, HttpContext http,
        HubSessions hubs, UserManager<StrUser> users, StrDbContext db, AuditLog audit, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (user is null) return Results.NotFound();
        if (string.IsNullOrEmpty(request.TemporaryPassword)) return Error("Escribe una contraseña temporal.");
        // Se valida antes de quitar la anterior: una contraseña rechazada no deja al usuario sin ninguna.
        foreach (var validator in users.PasswordValidators)
        {
            var valid = await validator.ValidateAsync(users, user, request.TemporaryPassword);
            if (!valid.Succeeded) return Errors(valid);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // El mismo bloqueo que los demás cambios de usuarios, y releerlo: dos contraseñas temporales a la vez para el
        // mismo usuario se hacen una tras otra en lugar de chocar.
        await LockAdminsAsync(db, ct);
        await db.Entry(user).ReloadAsync(ct);
        // Cada paso puede fallar: se contesta con su error, sin guardar nada, en lugar de un 500 al guardar.
        foreach (var step in new Func<Task<IdentityResult>>[]
        {
            () => users.RemovePasswordAsync(user),
            () => users.AddPasswordAsync(user, request.TemporaryPassword),
            () => users.SetLockoutEndDateAsync(user, null),
            () => users.ResetAccessFailedCountAsync(user),
            () => { user.MustChangePassword = true; return users.UpdateAsync(user); },
        })
        {
            var result = await step();
            if (!result.Succeeded) return Errors(result);
        }
        audit.Add(new AuditEvent(AuditActions.UserPasswordReset, "ok", UserName: Actor(http), Target: user.UserName, Ip: Ip(http)));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // Después del commit: si se cerraran antes y el cambio fallara, el usuario perdería su conexión por nada.
        hubs.Close(user.Id);
        return Results.NoContent();
    }

    private static async Task<IResult> SetActiveAsync(long id, bool active, HttpContext http, HubSessions hubs, UserManager<StrUser> users,
        StrDbContext db, AuditLog audit, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (user is null) return Results.NotFound();
        if (user.IsActive == active) return Results.NoContent();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAdminsAsync(db, ct);
        // Se lee otra vez ya con el bloqueo: con un doble clic, o dos administradores a la vez, el otro request pudo
        // cambiarlo. Con los datos de antes, guardar fallaba por concurrencia y el administrador veía un 500.
        await db.Entry(user).ReloadAsync(ct);
        if (user.IsActive == active) return Results.NoContent();
        if (!active && await users.IsInRoleAsync(user, Roles.Admin) && !await AnotherActiveAdminAsync(db, user, ct))
            return LastAdmin();

        user.IsActive = active;
        var updated = await users.UpdateAsync(user);
        if (!updated.Succeeded) return Errors(updated);
        // Desactivar corta las sesiones abiertas: la validación de la cookie revisa IsActive en cada request.
        var stamped = await users.UpdateSecurityStampAsync(user);
        if (!stamped.Succeeded) return Errors(stamped);
        audit.Add(new AuditEvent(active ? AuditActions.UserActivated : AuditActions.UserDeactivated, "ok", UserName: Actor(http),
            Target: user.UserName, Ip: Ip(http)));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // Después del commit: si se cerraran antes y el cambio fallara, el usuario perdería su conexión por nada.
        hubs.Close(user.Id);
        return Results.NoContent();
    }
}
