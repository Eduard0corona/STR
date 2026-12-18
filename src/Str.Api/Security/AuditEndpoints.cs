using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Persistence;

namespace Str.Api.Security;

public sealed record AuditRow(long Id, DateTimeOffset At, string? UserName, string? Device, string Action, string? Target,
    string Result, string? Ip, string? Detail);

/// <summary>Consulta de la bitácora: solo lectura, la más reciente primero.</summary>
public static class AuditEndpoints
{
    public const int DefaultLimit = 200;
    public const int MaxLimit = 1000;

    public static void Map(WebApplication app) =>
        app.MapGet("/api/audit", QueryAsync).RequireAuthorization(Policies.Audit);

    private static async Task<IResult> QueryAsync(StrDbContext db, string? user, string? action, DateTimeOffset? from,
        DateTimeOffset? to, int? limit, CancellationToken ct)
    {
        var query = db.AuditLog.AsNoTracking();
        // Los nombres de usuario no distinguen mayúsculas al entrar (Identity los normaliza); al buscar, tampoco.
        if (!string.IsNullOrWhiteSpace(user))
        {
            var name = user.Trim().ToLowerInvariant();
            query = query.Where(a => a.UserName != null && a.UserName.ToLower() == name);
        }
        if (!string.IsNullOrWhiteSpace(action)) query = query.Where(a => a.Action == action.Trim());
        if (from is { } f) query = query.Where(a => a.At >= f.ToUniversalTime());
        if (to is { } t) query = query.Where(a => a.At <= t.ToUniversalTime());
        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var rows = await query.OrderByDescending(a => a.At).ThenByDescending(a => a.Id).Take(take)
            .Select(a => new AuditRow(a.Id, a.At, a.UserName, a.Device, a.Action, a.Target, a.Result, a.Ip, a.Detail))
            .ToListAsync(ct);
        return Results.Ok(rows);
    }
}
