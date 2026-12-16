using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Str.Application.Abstractions;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Monitoring;

/// <summary>
/// Los requests rechazados, en rejected_requests. Cada llamada usa su propio contexto: guardar un rechazo no puede
/// arrastrar cambios pendientes del request que lo rechazó, ni quedar dentro de su transacción.
/// </summary>
public sealed class EfRejectedRequestLog(IServiceScopeFactory scopes, int keep = EfRejectedRequestLog.DefaultKeep)
    : IRejectedRequestLog
{
    /// <summary>
    /// Cuántos se guardan por origen. La vista Técnico muestra los 20 más recientes; el resto queda para revisarlo en la
    /// base, sin que un PLC que manda requests mal formados en un ciclo la llene.
    /// </summary>
    public const int DefaultKeep = 1000;

    public async Task RecordAsync(RejectedRequest request, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StrDbContext>();
        db.RejectedRequests.Add(new RejectedRequestRecord
        {
            Source = request.Source,
            At = request.At,
            Endpoint = request.Endpoint,
            StatusCode = request.StatusCode,
            Station = request.Station,
            RequestId = request.RequestId,
            Reason = request.Reason,
        });
        await db.SaveChangesAsync(ct);

        // Borra los que pasan del tope. Si todavía no hay tantos, la subconsulta da NULL y no borra nada.
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM rejected_requests
            WHERE source = {request.Source} AND id <= (
                SELECT id FROM rejected_requests WHERE source = {request.Source}
                ORDER BY id DESC OFFSET {keep} LIMIT 1)
            """, ct);
    }

    public async Task<IReadOnlyList<RejectedRequest>> RecentAsync(string source, int limit, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StrDbContext>();
        return await db.RejectedRequests.AsNoTracking()
            .Where(r => r.Source == source)
            .OrderByDescending(r => r.Id)
            .Take(limit)
            .Select(r => new RejectedRequest(r.Source, r.At, r.Endpoint, r.StatusCode, r.Station, r.RequestId, r.Reason))
            .ToListAsync(ct);
    }
}
