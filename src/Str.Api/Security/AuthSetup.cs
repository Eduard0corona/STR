using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Identity;
using Str.Infrastructure.Persistence;

namespace Str.Api.Security;

/// <summary>
/// Usuarios, cookie de sesión y políticas (diseño de seguridad; ADR 0022). La cookie es de mismo origen: el dashboard,
/// la API y SignalR los sirve la misma API, así que no hay CORS ni tokens en el navegador.
/// </summary>
public static class AuthSetup
{
    public const string RequireHttpsKey = "Auth:RequireHttps";
    public const string RequestHeader = "X-STR-Request";

    /// <summary>Identity con las reglas de contraseña y bloqueo del diseño. Lo usan la API y el comando de administración.</summary>
    public static IServiceCollection AddStrIdentity(this IServiceCollection services)
    {
        services.TryAddTimeProvider();
        services
            .AddIdentityCore<StrUser>(o =>
            {
                o.Password.RequiredLength = 12;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequiredUniqueChars = 1;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;
                o.User.RequireUniqueEmail = false;
            })
            .AddRoles<IdentityRole<long>>()
            .AddEntityFrameworkStores<StrDbContext>()
            .AddSignInManager()
            .AddErrorDescriber<SpanishIdentityErrors>()
            .AddPasswordValidator<CommonPasswordValidator>();
        return services;
    }

    private static void TryAddTimeProvider(this IServiceCollection services)
    {
        if (services.All(d => d.ServiceType != typeof(TimeProvider))) services.AddSingleton(TimeProvider.System);
    }

    public static IServiceCollection AddStrAuth(this IServiceCollection services, IConfiguration config)
    {
        services.AddStrIdentity();
        services.AddLoginLimit();
        services.AddSingleton<UnknownUserLockout>();
        // Para cerrar el tiempo real de una pantalla revocada, como el de un usuario desactivado.
        services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, Hubs.StrUserIdProvider>();
        // Las llaves que cifran la cookie. En memoria, cada reinicio de STR (actualizar, renovar el certificado, un
        // Restart=on-failure) dejaría a todos fuera. systemd da /var/lib/str con StateDirectory= y lo dice en
        // STATE_DIRECTORY; DataProtection:KeysDirectory lo cambia.
        var dataProtection = services.AddDataProtection().SetApplicationName("STR");
        if (KeysDirectory(config) is { } keys) dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keys));
        var requireHttps = config.GetValue(RequireHttpsKey, true);
        services.AddSingleton(new SessionLimits(SessionRules.IdleFrom(config)));
        services
            .AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, o =>
            {
                o.Cookie.Name = requireHttps ? "__Host-str" : "str";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
                o.Cookie.Path = "/";
                o.SlidingExpiration = false;
                o.ExpireTimeSpan = SessionRules.DeviceMaximum;
                // Es una API: sin sesión o sin permiso contesta 401 o 403, no redirige a una página de inicio.
                o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
                o.Events.OnValidatePrincipal = ValidateSessionAsync;
            });
        services.AddAuthorization(o =>
        {
            // Todo endpoint pide sesión salvo los que dicen AllowAnonymous (salud, integraciones, inicio de sesión).
            o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            foreach (var (policy, roles) in Policies.RolesOf)
                o.AddPolicy(policy, p => p.RequireAuthenticatedUser().RequireRole(roles));
        });
        return services;
    }

    public const string KeysDirectoryKey = "DataProtection:KeysDirectory";
    public const string PasswordClaim = "str:pw";

    public static string? KeysDirectory(IConfiguration config) =>
        config[KeysDirectoryKey] is { Length: > 0 } configured ? configured
        : Environment.GetEnvironmentVariable("STATE_DIRECTORY") is { Length: > 0 } state ? Path.Combine(state.Split(':')[0], "keys")
        : null;

    /// <summary>
    /// Una huella de la contraseña vigente, que va en la cookie. Si la contraseña cambia (la cambió su dueño o un
    /// administrador le dio una temporal), las sesiones abiertas con la anterior dejan de servir: una cookie robada no
    /// sobrevive al cambio. No revela nada del hash: son 16 caracteres de un SHA-256 del hash.
    /// </summary>
    public static string PasswordFingerprint(string? passwordHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash ?? "")))[..16];

    /// <summary>Los tiempos de la sesión, guardados en la cookie como segundos Unix.</summary>
    public static IEnumerable<Claim> SessionClaims(DateTimeOffset now) =>
    [
        new(SessionRules.IssuedClaim, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
        new(SessionRules.LastActivityClaim, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
    ];

    /// <summary>Los endpoints que responden aunque la base no: el estado del sistema y el diagnóstico.</summary>
    private static bool ServesWithoutDatabase(PathString path) =>
        path.StartsWithSegments("/api/status") || path.StartsWithSegments("/api/diagnostics")
        || path.StartsWithSegments("/api/health");

    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        if (principal?.Identity is not ClaimsIdentity identity) return;
        var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        if (!TryRead(identity, SessionRules.IssuedClaim, out var issued) ||
            !TryRead(identity, SessionRules.LastActivityClaim, out var last))
        {
            await RejectAsync(context);
            return;
        }
        // El hub de SignalR tampoco es uso: el navegador no puede mandar headers propios en el WebSocket, y cada
        // reconexión (Wi-Fi, reinicio de STR) le daría 30 minutos más a una pantalla que nadie toca.
        var request = context.HttpContext.Request;
        var background = request.Headers[SessionRules.BackgroundHeader] == "1" || request.Path.StartsWithSegments("/hubs");
        var device = identity.HasClaim(c => c.Type == DeviceClaims.DeviceId);
        var idle = context.HttpContext.RequestServices.GetService<SessionLimits>()?.PersonIdle;
        var decision = SessionRules.Evaluate(issued, last, now, background, device, idle);
        if (decision == SessionDecision.Expire)
        {
            await RejectAsync(context);
            return;
        }

        if (device)
        {
            // Una pantalla no tiene usuario: lo que se revisa es que no la hayan revocado. Una consulta por request, como
            // con las personas, así que revocarla la saca en su siguiente consulta.
            if (!await DeviceStillValidAsync(context, identity)) await RejectAsync(context);
            return;
        }

        // La cookie no basta: el usuario pudo desactivarse o cambiar de roles desde que inició sesión. Una consulta por
        // request, por llave primaria, en una red local con pocos usuarios.
        var changed = false;
        if (identity.FindFirst(ClaimTypes.NameIdentifier)?.Value is { } userId)
        {
            var services = context.HttpContext.RequestServices;
            var users = services.GetRequiredService<UserManager<StrUser>>();
            StrUser? user;
            try
            {
                user = await users.FindByIdAsync(userId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ServesWithoutDatabase(request.Path))
            {
                // El estado y el diagnóstico tienen que contestar justo cuando la base cae: es como Soporte ve la base en
                // rojo. Sin base no se puede revisar si el usuario sigue activo; vale lo que dice la cookie, que sigue
                // firmada y con sus tiempos. Todo lo demás necesita la base y falla igual.
                services.GetRequiredService<ILoggerFactory>().CreateLogger("Str.Api.Security.Session")
                    .LogWarning(ex, "Sin base para revisar la sesión de {UserId}: se usa la cookie para {Path}.", userId, request.Path);
                return;
            }
            if (user is null || !user.IsActive
                || (!device && identity.FindFirst(PasswordClaim)?.Value != PasswordFingerprint(user.PasswordHash)))
            {
                await RejectAsync(context);
                return;
            }
            var stampType = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<IdentityOptions>>()
                .Value.ClaimsIdentity.SecurityStampClaimType;
            if (identity.FindFirst(stampType)?.Value != user.SecurityStamp)
            {
                // Roles nuevos o contraseña restablecida: se rehace la identidad con los datos de hoy y se conservan los
                // tiempos de la sesión, que no vuelven a empezar.
                var fresh = await services.GetRequiredService<SignInManager<StrUser>>().CreateUserPrincipalAsync(user);
                var freshIdentity = (ClaimsIdentity)fresh.Identity!;
                freshIdentity.AddClaims(identity.Claims
                    .Where(c => c.Type is SessionRules.IssuedClaim or SessionRules.LastActivityClaim or DeviceClaims.DeviceId
                        or PasswordClaim)
                    .Select(c => new Claim(c.Type, c.Value)));
                if (user.MustChangePassword) freshIdentity.AddClaim(new Claim(AuthEndpoints.MustChangeClaim, "1"));
                principal = fresh;
                identity = freshIdentity;
                changed = true;
            }
        }

        if (decision == SessionDecision.Touch)
        {
            identity.RemoveClaim(identity.FindFirst(SessionRules.LastActivityClaim));
            identity.AddClaim(new Claim(SessionRules.LastActivityClaim,
                now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
            changed = true;
        }
        if (changed)
        {
            context.ReplacePrincipal(principal);
            context.ShouldRenew = true;
        }
    }

    private static async Task<bool> DeviceStillValidAsync(CookieValidatePrincipalContext context, ClaimsIdentity identity)
    {
        if (!long.TryParse(identity.FindFirst(DeviceClaims.DeviceId)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var id))
            return false;
        var services = context.HttpContext.RequestServices;
        try
        {
            var db = services.GetRequiredService<StrDbContext>();
            return await db.Devices.AsNoTracking().AnyAsync(d => d.Id == id && d.RevokedAt == null,
                context.HttpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ServesWithoutDatabase(context.HttpContext.Request.Path))
        {
            // Una pantalla de salud tiene que poder mostrar la base en rojo justo cuando cae.
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Str.Api.Security.Session")
                .LogWarning(ex, "Sin base para revisar la pantalla {DeviceId}: se usa la cookie.", id);
            return true;
        }
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
    }

    private static bool TryRead(ClaimsIdentity identity, string type, out DateTimeOffset value)
    {
        value = default;
        if (!long.TryParse(identity.FindFirst(type)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            return false;
        value = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return true;
    }

    /// <summary>Autenticación, autorización y la protección contra CSRF, en ese orden.</summary>
    public static void UseStrAuth(this WebApplication app)
    {
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseAuthorization();
        // Además de SameSite=Strict: un formulario de otro sitio no puede mandar un header propio sin que el navegador
        // pida permiso (CORS), y STR no lo da.
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var changes = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
                && !HttpMethods.IsOptions(request.Method);
            var guarded = request.Path.StartsWithSegments("/api") || request.Path.StartsWithSegments("/auth");
            if (changes && guarded && !request.Path.StartsWithSegments("/auth/login") && request.Headers[RequestHeader] != "1")
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { error = $"Falta el header {RequestHeader}." });
                return;
            }
            await next();
        });
    }
}

/// <summary>La inactividad de una persona que aplica esta corrida (SessionRules.IdleFrom).</summary>
public sealed record SessionLimits(TimeSpan PersonIdle);

/// <summary>
/// La sesión de una pantalla registrada (ADR 0024). No tiene usuario: su nombre, su id y un rol por vista, que las
/// políticas aceptan como a un rol de persona (Policies.RolesOf).
/// </summary>
public static class DeviceClaims
{
    public const string DeviceId = "str:device";
    public const string RolePrefix = "Pantalla:";
    public static string RoleFor(string view) => RolePrefix + view;

    public static ClaimsPrincipal Principal(Device device, DateTimeOffset now)
    {
        var identity = new ClaimsIdentity(IdentityConstants.ApplicationScheme, ClaimTypes.Name, ClaimTypes.Role);
        identity.AddClaim(new Claim(ClaimTypes.Name, device.Name));
        identity.AddClaim(new Claim(DeviceId, device.Id.ToString(CultureInfo.InvariantCulture)));
        identity.AddClaims(device.Views.Select(v => new Claim(ClaimTypes.Role, RoleFor(v))));
        identity.AddClaims(AuthSetup.SessionClaims(now));
        return new ClaimsPrincipal(identity);
    }

    public static long? IdOf(ClaimsPrincipal user) =>
        long.TryParse(user.FindFirst(DeviceId)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;
}

/// <summary>Los mensajes de Identity que ve la gente, en español.</summary>
public sealed class SpanishIdentityErrors : IdentityErrorDescriber
{
    public override IdentityError ConcurrencyFailure() =>
        new() { Code = nameof(ConcurrencyFailure), Description = "Alguien más cambió este usuario al mismo tiempo. Vuelve a intentarlo." };

    public override IdentityError PasswordTooShort(int length) =>
        new() { Code = nameof(PasswordTooShort), Description = $"La contraseña debe tener al menos {length} caracteres." };

    public override IdentityError PasswordMismatch() =>
        new() { Code = nameof(PasswordMismatch), Description = "La contraseña actual no es correcta." };

    public override IdentityError DuplicateUserName(string userName) =>
        new() { Code = nameof(DuplicateUserName), Description = $"Ya existe el usuario «{userName}»." };

    public override IdentityError InvalidUserName(string? userName) =>
        new() { Code = nameof(InvalidUserName), Description = $"«{userName}» no es un nombre de usuario válido: usa letras, números, punto, guion, guion bajo, arroba o «+»." };

    public override IdentityError DefaultError() =>
        new() { Code = nameof(DefaultError), Description = "No se pudo completar la operación." };
}
