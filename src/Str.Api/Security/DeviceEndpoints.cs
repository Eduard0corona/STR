using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Str.Api.Hubs;
using Str.Infrastructure.Audit;
using Str.Infrastructure.Identity;
using Str.Infrastructure.Persistence;

namespace Str.Api.Security;

public sealed record DeviceRow(long Id, string Name, string[] Views, string CreatedBy, DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt, string? RevokedBy);
public sealed record CreateDeviceRequest(string? Name, string[]? Views);

/// <summary>
/// Las pantallas de la planta (ADR 0024). Un administrador da de alta la pantalla y, desde el navegador de esa PC, la
/// registra: su sesión de persona se cierra y queda la de la pantalla, que no vence por falta de uso. Revocarla la saca en
/// su siguiente consulta y cierra su tiempo real.
/// </summary>
public static class DeviceEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/admin/devices").RequireAuthorization(Policies.Administer);
        group.MapGet("", ListAsync);
        group.MapPost("", CreateAsync);
        group.MapPost("/{id:long}/revoke", RevokeAsync);
        group.MapPost("/{id:long}/register-this", RegisterThisAsync);
    }

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
    private static string Actor(HttpContext http) => http.User.Identity?.Name ?? "";
    private static IResult Error(string message) => Results.BadRequest(new { errors = new[] { message } });

    private static async Task<IResult> ListAsync(StrDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Devices.AsNoTracking()
            .OrderBy(d => d.RevokedAt != null).ThenBy(d => d.Name)
            .Select(d => new DeviceRow(d.Id, d.Name, d.Views, d.CreatedBy, d.CreatedAt, d.RevokedAt, d.RevokedBy))
            .ToListAsync(ct));

    private static async Task<IResult> CreateAsync(CreateDeviceRequest request, HttpContext http, StrDbContext db,
        AuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0) return Error("Escribe el nombre de la pantalla, como la reconocen en la planta.");
        if (name.Length > Device.MaxName) return Error($"El nombre lleva a lo más {Device.MaxName} caracteres.");
        if (name.Any(char.IsControl)) return Error("El nombre no puede llevar saltos de línea ni caracteres de control.");
        var views = (request.Views ?? []).Select(v => v?.Trim() ?? "").Where(v => v.Length > 0).Distinct().ToArray();
        if (views.Length == 0) return Error("Elige qué muestra la pantalla: Operación, Salud o las dos.");
        if (views.FirstOrDefault(v => !Device.AllViews.Contains(v)) is { } unknown)
            return Error($"Una pantalla solo puede mostrar Operación o Salud, no «{unknown}».");
        if (await db.Devices.AnyAsync(d => d.Name == name, ct))
            return Results.Conflict(new { errors = new[] { $"Ya hay una pantalla «{name}»." } });

        var device = new Device(name, [.. Device.AllViews.Where(views.Contains)], Actor(http), time.GetUtcNow());
        db.Devices.Add(device);
        audit.Add(new AuditEvent(AuditActions.DeviceCreated, "ok", UserName: Actor(http), Device: name, Ip: Ip(http),
            Detail: string.Join(", ", device.Views)));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_devices_name" })
        {
            // Otro administrador la dio de alta al mismo tiempo.
            return Results.Conflict(new { errors = new[] { $"Ya hay una pantalla «{name}»." } });
        }
        return Results.Ok(Row(device));
    }

    private static async Task<IResult> RevokeAsync(long id, HttpContext http, StrDbContext db, AuditLog audit,
        HubSessions hubs, TimeProvider time, CancellationToken ct)
    {
        var device = await db.Devices.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (device is null) return Results.NotFound(new { errors = new[] { "No existe esa pantalla." } });
        if (device.IsRevoked) return Results.NoContent();
        device.Revoke(Actor(http), time.GetUtcNow());
        audit.Add(new AuditEvent(AuditActions.DeviceRevoked, "ok", UserName: Actor(http), Device: device.Name, Ip: Ip(http)));
        await db.SaveChangesAsync(ct);
        // Después de guardar: su siguiente consulta ya da 401, y su tiempo real se cierra ahora.
        hubs.CloseDevice(device.Id);
        return Results.NoContent();
    }

    private static async Task<IResult> RegisterThisAsync(long id, HttpContext http, StrDbContext db, AuditLog audit,
        TimeProvider time, CancellationToken ct)
    {
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct);
        if (device is null) return Results.NotFound(new { errors = new[] { "No existe esa pantalla." } });
        if (device.IsRevoked)
            return Results.Conflict(new { errors = new[] { $"La pantalla «{device.Name}» está revocada: da de alta otra." } });

        await audit.RecordNowAsync(new AuditEvent(AuditActions.DeviceRegistered, "ok", UserName: Actor(http),
            Device: device.Name, Ip: Ip(http)), ct);
        // Se cambia la sesión del administrador por la de la pantalla: quien la use después no queda como administrador.
        // Persistente para que sobreviva a reiniciar la PC; vence a los 30 días (SessionRules.DeviceMaximum).
        await http.SignOutAsync(IdentityConstants.ApplicationScheme);
        await http.SignInAsync(IdentityConstants.ApplicationScheme, DeviceClaims.Principal(device, time.GetUtcNow()),
            new AuthenticationProperties { IsPersistent = true });
        return Results.Ok(new Me(device.Name, device.Name, [], false, new DeviceInfo(device.Id, device.Name, device.Views), false));
    }

    private static DeviceRow Row(Device d) => new(d.Id, d.Name, d.Views, d.CreatedBy, d.CreatedAt, d.RevokedAt, d.RevokedBy);
}
