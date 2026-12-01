using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Str.Infrastructure.Persistence;

/// <summary>Prepara la base al arrancar la API.</summary>
public static class DatabaseStartup
{
    /// <summary>
    /// En desarrollo aplica las migraciones pendientes. Fuera de desarrollo no cambia el esquema: las migraciones se
    /// aplican antes de desplegar (README, «Migraciones»), y si faltan, la API no arranca, porque sus workers fallarían
    /// en ciclo contra tablas o columnas que no existen. Si la base no responde, arranca igual y lo registra, como
    /// antes de esta comprobación: qué hacer con la línea cuando STR o la base caen sigue abierto con la planta.
    /// </summary>
    public static async Task PrepareAsync(StrDbContext db, bool isDevelopment, ILogger log, CancellationToken ct)
    {
        if (isDevelopment)
        {
            await db.Database.MigrateAsync(ct);
            return;
        }

        IReadOnlyList<string> pending;
        try
        {
            pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        }
        catch (DbException ex)
        {
            log.LogWarning(ex, "No se pudo comprobar si la base tiene todas las migraciones: la base no respondió");
            return;
        }

        if (pending.Count == 0) return;

        var message = $"A la base le faltan migraciones: {string.Join(", ", pending)}. "
            + "Aplícalas antes de arrancar la API (README, sección «Migraciones»).";
        log.LogCritical("{Message}", message);
        throw new InvalidOperationException(message);
    }
}
