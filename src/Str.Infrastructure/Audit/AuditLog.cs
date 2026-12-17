using Microsoft.Extensions.DependencyInjection;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Audit;

/// <summary>
/// Escribe en la bitácora. Add va en la transacción de quien llama (una liberación y su entrada se guardan juntas o
/// ninguna); RecordNowAsync guarda sola, con su propio contexto, para lo que no es parte de un cambio (un inicio de sesión
/// fallido) y sin arrastrar cambios pendientes del request.
/// </summary>
public sealed class AuditLog(StrDbContext db, IServiceScopeFactory scopes, TimeProvider time)
{
    // Los largos de la tabla: un valor más largo no puede hacer fallar la acción que se anota.
    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    private AuditEntry Entry(AuditEvent e) => new()
    {
        At = time.GetUtcNow(),
        UserName = Cut(e.UserName, 256),
        Device = Cut(e.Device, 100),
        Action = Cut(e.Action, 100)!,
        Target = Cut(e.Target, 200),
        Result = Cut(e.Result, 20)!,
        Ip = Cut(e.Ip, 64),
        Detail = Cut(e.Detail, 500),
    };

    public void Add(AuditEvent e) => db.AuditLog.Add(Entry(e));

    public async Task RecordNowAsync(AuditEvent e, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var own = scope.ServiceProvider.GetRequiredService<StrDbContext>();
        own.AuditLog.Add(Entry(e));
        await own.SaveChangesAsync(ct);
    }
}
