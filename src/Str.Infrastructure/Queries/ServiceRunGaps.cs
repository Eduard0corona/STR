using Microsoft.EntityFrameworkCore;
using Str.Infrastructure.Persistence;

namespace Str.Infrastructure.Queries;

/// <summary>
/// Un hueco en que STR no estuvo corriendo. Si STR se detuvo bien (<c>Clean</c>), From es la hora exacta en que se
/// detuvo; si se cayó, es su último latido, así que pudo haber seguido corriendo hasta un minuto más.
/// </summary>
public sealed record Downtime(DateTimeOffset From, DateTimeOffset To, bool Clean);

public static class ServiceRunGaps
{
    /// <summary>
    /// Los huecos entre corridas, del más viejo al más nuevo. La última corrida es la que está corriendo, así que no
    /// deja hueco después. Si dos corridas se encimaran (dos procesos a la vez), no hay hueco entre ellas.
    /// </summary>
    public static IReadOnlyList<Downtime> Between(IEnumerable<ServiceRun> runs)
    {
        var gaps = new List<Downtime>();
        DateTimeOffset? end = null;
        var clean = true;
        foreach (var run in runs.OrderBy(r => r.StartedAt))
        {
            if (end is { } e && run.StartedAt > e) gaps.Add(new Downtime(e, run.StartedAt, clean));

            var runEnd = run.StoppedAt ?? run.LastSeenAt;
            if (end is null || runEnd > end)
            {
                end = runEnd;
                clean = run.StoppedAt is not null;
            }
        }
        return gaps;
    }

    /// <summary>Los huecos que tocan el periodo [from, to], del más viejo al más nuevo.</summary>
    public static async Task<IReadOnlyList<Downtime>> OverlappingAsync(
        StrDbContext db, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        // La corrida anterior al periodo y la siguiente cierran los huecos que empiezan antes o terminan después. De las
        // anteriores cuenta la que terminó al último, no la que arrancó al último: con dos procesos a la vez, la más
        // nueva pudo detenerse antes que la otra.
        var before = await db.ServiceRuns.AsNoTracking()
            .Where(r => r.StartedAt < from).OrderByDescending(r => r.StoppedAt ?? r.LastSeenAt).Take(1).ToListAsync(ct);
        var within = await db.ServiceRuns.AsNoTracking()
            .Where(r => r.StartedAt >= from && r.StartedAt <= to).ToListAsync(ct);
        var after = await db.ServiceRuns.AsNoTracking()
            .Where(r => r.StartedAt > to).OrderBy(r => r.StartedAt).Take(1).ToListAsync(ct);

        return Between(before.Concat(within).Concat(after))
            .Where(g => g.To > from && g.From < to)
            .ToList();
    }
}
