using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Str.Infrastructure.Audit;
using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Identity;
using Str.Infrastructure.Persistence;

namespace Str.Api.Security;

public sealed record LoginRequest(string? UserName, string? Password);
public sealed record ChangePasswordRequest(string? Current, string? New);
public sealed record DeviceInfo(long Id, string Name, string[] Views);
public sealed record Me(string UserName, string DisplayName, string[] Roles, bool MustChangePassword, DeviceInfo? Device, bool SimulatorEnabled);

/// <summary>Iniciar y cerrar sesión, quién soy y cambiar la contraseña. Todo queda en la bitácora.</summary>
public static class AuthEndpoints
{
    public const string LoginLimit = "login";
    public const string MustChangeClaim = "str:must-change";
    private const string BadCredentials = "Usuario o contraseña incorrectos.";
    private const string LockedOut = "Demasiados intentos fallidos. Espera antes de volver a intentar.";

    /// <summary>10 intentos de inicio de sesión por minuto por IP; se suma al bloqueo por usuario de Identity.</summary>
    public static IServiceCollection AddLoginLimit(this IServiceCollection services) =>
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (c, ct) =>
                await c.HttpContext.Response.WriteAsJsonAsync(new { error = "Demasiados intentos. Espera un minuto." }, ct);
            o.AddPolicy(LoginLimit, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "sin-ip",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

    public static void Map(WebApplication app)
    {
        // Con la contraseña temporal solo se puede cambiarla: lo demás contesta 403.
        app.Use(async (context, next) =>
        {
            if (context.User.HasClaim(MustChangeClaim, "1") && !context.Request.Path.StartsWithSegments("/auth"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "Cambia tu contraseña temporal." });
                return;
            }
            await next();
        });

        app.MapPost("/auth/login", LoginAsync).AllowAnonymous().RequireRateLimiting(LoginLimit);
        app.MapPost("/auth/logout", LogoutAsync).RequireAuthorization();
        app.MapGet("/auth/me", MeAsync).RequireAuthorization();
        app.MapPost("/auth/password", ChangePasswordAsync).RequireAuthorization();
    }

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    private static async Task<IResult> LoginAsync(LoginRequest request, HttpContext http, UserManager<StrUser> users,
        SignInManager<StrUser> signIn, AuditLog audit, UnknownUserLockout unknownLockout, TimeProvider time, CancellationToken ct)
    {
        var userName = request.UserName?.Trim() ?? "";
        var user = userName.Length == 0 ? null : await users.FindByNameAsync(userName);
        // Un nombre que no es de un usuario activo se bloquea como uno real (UnknownUserLockout): si siempre contestara
        // 401, el 423 tras 5 intentos diría qué usuarios existen. Sin contraseña no cuenta, como con un usuario real.
        if ((user is null || !user.IsActive) && userName.Length > 0 && !string.IsNullOrEmpty(request.Password))
        {
            // La misma clave con la que FindByNameAsync buscó al usuario (ver UnknownUserLockout).
            var key = users.NormalizeName(userName);
            var until = unknownLockout.LockedUntil(key);
            if (until is null)
            {
                users.PasswordHasher.VerifyHashedPassword(user ?? new StrUser(), DummyHash.Value, request.Password);
                until = unknownLockout.Failed(key);
            }
            await audit.RecordNowAsync(new AuditEvent(AuditActions.LoginFailed, "fail", UserName: user?.UserName, Ip: Ip(http),
                Detail: (user is null ? "usuario desconocido" : "usuario desactivado") + (until is null ? "" : ", bloqueado")), ct);
            return until is null
                ? Results.Json(new { error = BadCredentials }, statusCode: StatusCodes.Status401Unauthorized)
                : Results.Json(new { error = LockedOut, until = WholeSecond(until) }, statusCode: StatusCodes.Status423Locked);
        }
        if (user is null || !user.IsActive || string.IsNullOrEmpty(request.Password))
        {
            // La misma respuesta para un usuario que no existe, uno desactivado o una contraseña mala: no se revela cuál.
            // También el mismo tiempo: sin esto, un usuario que no existe contesta antes, porque no se calcula el hash.
            users.PasswordHasher.VerifyHashedPassword(user ?? new StrUser(), DummyHash.Value, request.Password ?? "");
            // De un usuario desconocido no se guarda lo escrito: a veces es la contraseña, tecleada en el campo equivocado.
            await audit.RecordNowAsync(new AuditEvent(AuditActions.LoginFailed, "fail", UserName: user?.UserName, Ip: Ip(http),
                Detail: user is null ? "usuario desconocido" : user.IsActive ? "sin contraseña" : "usuario desactivado"), ct);
            return Results.Json(new { error = BadCredentials }, statusCode: StatusCodes.Status401Unauthorized);
        }

        var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (result.IsLockedOut)
        {
            var until = await users.GetLockoutEndDateAsync(user);
            await audit.RecordNowAsync(new AuditEvent(AuditActions.Locked, "fail", UserName: user.UserName, Ip: Ip(http)), ct);
            return Results.Json(new { error = LockedOut, until = WholeSecond(until) }, statusCode: StatusCodes.Status423Locked);
        }
        if (!result.Succeeded)
        {
            await audit.RecordNowAsync(new AuditEvent(AuditActions.LoginFailed, "fail", UserName: user.UserName, Ip: Ip(http)), ct);
            return Results.Json(new { error = BadCredentials }, statusCode: StatusCodes.Status401Unauthorized);
        }

        await SignInAsync(http, signIn, user, time.GetUtcNow());
        await audit.RecordNowAsync(new AuditEvent(AuditActions.Login, "ok", UserName: user.UserName, Ip: Ip(http)), ct);
        return Results.Ok(await MeOf(http, users, user));
    }

    /// <summary>
    /// El fin de un bloqueo, al segundo siguiente. El de un usuario real sale de PostgreSQL, con microsegundos, y el de un
    /// nombre desconocido de la memoria, con ticks: con sus decimales, contarlos diría si el usuario existe. Hacia arriba,
    /// para que quien espere hasta esa hora no encuentre el bloqueo todavía puesto.
    /// </summary>
    private static DateTimeOffset? WholeSecond(DateTimeOffset? until) =>
        until is not { } u ? null
            : u.Ticks % TimeSpan.TicksPerSecond == 0 ? u
            : new DateTimeOffset(u.Ticks - u.Ticks % TimeSpan.TicksPerSecond + TimeSpan.TicksPerSecond, u.Offset);

    private static readonly Lazy<string> DummyHash =
        new(() => new PasswordHasher<StrUser>().HashPassword(new StrUser(), Guid.NewGuid().ToString()));

    private static async Task SignInAsync(HttpContext http, SignInManager<StrUser> signIn, StrUser user, DateTimeOffset now)
    {
        var principal = await signIn.CreateUserPrincipalAsync(user);
        var identity = (ClaimsIdentity)principal.Identity!;
        identity.AddClaims(AuthSetup.SessionClaims(now));
        identity.AddClaim(new Claim(AuthSetup.PasswordClaim, AuthSetup.PasswordFingerprint(user.PasswordHash)));
        if (user.MustChangePassword) identity.AddClaim(new Claim(MustChangeClaim, "1"));
        // Cookie de sesión del navegador: no sobrevive a cerrarlo, y las reglas de 30 min y 12 h la cortan antes.
        await http.SignInAsync(IdentityConstants.ApplicationScheme, principal,
            new AuthenticationProperties { IsPersistent = false });
    }

    // El dashboard muestra el Simulador solo con el interruptor encendido; la API lo exige igual (SimulatorEndpoints).
    private static async Task<Me> MeOf(HttpContext http, UserManager<StrUser> users, StrUser user) =>
        new(user.UserName!, user.DisplayName, [.. await users.GetRolesAsync(user)], user.MustChangePassword, null,
            http.RequestServices.GetRequiredService<IOptions<SimulatorOptions>>().Value.Enabled);

    private static async Task<IResult> LogoutAsync(HttpContext http, AuditLog audit, CancellationToken ct)
    {
        var name = http.User.Identity?.Name;
        var device = DeviceClaims.IdOf(http.User) is not null;
        await http.SignOutAsync(IdentityConstants.ApplicationScheme);
        await audit.RecordNowAsync(new AuditEvent(AuditActions.Logout, "ok", UserName: device ? null : name,
            Device: device ? name : null, Ip: Ip(http)), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> MeAsync(HttpContext http, UserManager<StrUser> users, StrDbContext db, CancellationToken ct)
    {
        // Una pantalla registrada no tiene usuario: el dashboard se pone en modo pantalla con sus vistas.
        if (DeviceClaims.IdOf(http.User) is { } deviceId)
        {
            var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == deviceId && d.RevokedAt == null, ct);
            return device is null
                ? Results.Unauthorized()
                : Results.Ok(new Me(device.Name, device.Name, [], false, new DeviceInfo(device.Id, device.Name, device.Views), false));
        }
        var user = await users.GetUserAsync(http.User);
        return user is null ? Results.Unauthorized() : Results.Ok(await MeOf(http, users, user));
    }

    private static async Task<IResult> ChangePasswordAsync(ChangePasswordRequest request, HttpContext http,
        UserManager<StrUser> users, SignInManager<StrUser> signIn, AuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null) return Results.Unauthorized();
        // La contraseña actual cuenta para el bloqueo, como al entrar: con una sesión robada no se puede adivinar sin freno.
        var current = await signIn.CheckPasswordSignInAsync(user, request.Current ?? "", lockoutOnFailure: true);
        if (current.IsLockedOut)
        {
            await audit.RecordNowAsync(new AuditEvent(AuditActions.Locked, "fail", UserName: user.UserName, Ip: Ip(http),
                Detail: "al cambiar la contraseña"), ct);
            await http.SignOutAsync(IdentityConstants.ApplicationScheme);
            return Results.Json(new { error = "Demasiados intentos fallidos. Espera antes de volver a intentar." },
                statusCode: StatusCodes.Status423Locked);
        }
        if (!current.Succeeded)
            return Results.BadRequest(new { errors = new[] { "La contraseña actual no es correcta." } });
        // Si la nueva fuera la misma, el cambio obligatorio se cumpliría sin cambiar nada: la temporal la conoce quien la dio.
        if (request.New == request.Current)
            return Results.BadRequest(new { errors = new[] { "La contraseña nueva tiene que ser distinta de la actual." } });
        var result = await users.ChangePasswordAsync(user, request.Current ?? "", request.New ?? "");
        if (!result.Succeeded)
            return Results.BadRequest(new { errors = result.Errors.Select(e => e.Description).ToArray() });
        user.MustChangePassword = false;
        await users.UpdateAsync(user);
        await SignInAsync(http, signIn, user, time.GetUtcNow());
        await audit.RecordNowAsync(new AuditEvent(AuditActions.PasswordChanged, "ok", UserName: user.UserName, Ip: Ip(http)), ct);
        return Results.NoContent();
    }
}
