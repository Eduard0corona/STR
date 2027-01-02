using Microsoft.EntityFrameworkCore;
using Str.Api.Security;
using Str.Application.Abstractions;
using Str.Infrastructure.Appearance;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Persistence;

namespace Str.Api;

public sealed record ThemeRequest(string? Theme);

/// <summary>El tema de color de la planta (ADR 0028): lo elige un dueño y lo ven todos, también el inicio de sesión.</summary>
public static class ThemeEndpoints
{
    /// <summary>El aviso del tiempo real: las pantallas abiertas cambian sin recargar.</summary>
    public const string ChangedEvent = "theme";

    /// <summary>El nombre de la planta, para el inicio de sesión. Vacío, no se muestra nada.</summary>
    public const string PlantNameKey = "Plant:Name";

    public static void Map(WebApplication app)
    {
        // Sin sesión: el inicio de sesión también lleva el tema. Solo dice su nombre, no quién lo eligió.
        app.MapGet("/api/theme", async (StrDbContext db, CancellationToken ct) =>
            Results.Ok(new { theme = await db.PlantTheme.AsNoTracking().Select(t => t.Theme).SingleAsync(ct) })).AllowAnonymous();
        // También sin sesión: es lo que dice el inicio de sesión. Lo lee cualquiera en la red de la planta.
        app.MapGet("/api/plant", (IConfiguration config) =>
            Results.Ok(new { name = config[PlantNameKey]?.Trim() ?? "" })).AllowAnonymous();
        app.MapPut("/api/theme", ChangeAsync).RequireAuthorization(Policies.ChooseTheme);
    }

    private static async Task<IResult> ChangeAsync(ThemeRequest request, HttpContext http, StrDbContext db, AuditLog audit,
        IRealtimeNotifier notifier, TimeProvider time, CancellationToken ct)
    {
        if (request.Theme is not { } theme || !PlantTheme.Names.ContainsKey(theme))
            return Results.BadRequest(new { errors = new[] { "Elige uno de los temas de STR." } });

        var current = await db.PlantTheme.SingleAsync(ct);
        // Elegir el que ya está no cambia nada: ni entrada en la bitácora ni aviso.
        if (current.Theme == theme) return Results.NoContent();

        var user = http.User.Identity?.Name ?? "";
        var before = current.Theme;
        current.Change(theme, user, time.GetUtcNow());
        audit.Add(new AuditEvent(AuditActions.ThemeChanged, "ok", UserName: user, Target: PlantTheme.Names[theme],
            Ip: http.Connection.RemoteIpAddress?.ToString(), Detail: $"antes: {PlantTheme.Names.GetValueOrDefault(before, before)}"));
        await db.SaveChangesAsync(ct);

        // Después de guardar. Sin el token del request: el tema ya cambió, y quien lo eligió pudo cerrar la página.
        notifier.Queue(ChangedEvent, new { theme });
        await notifier.FlushAsync(CancellationToken.None);
        return Results.NoContent();
    }
}
