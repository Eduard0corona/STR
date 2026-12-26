using Microsoft.EntityFrameworkCore;
using Str.Domain.Traceability;

namespace Str.Application.Abstractions;

public interface IStrDbContext
{
    DbSet<Lot> Lots { get; }
    DbSet<InboundBin> InboundBins { get; }
    DbSet<Pack> Packs { get; }
    DbSet<OutboundBin> OutboundBins { get; }
    DbSet<UnlinkedWeight> UnlinkedWeights { get; }
    DbSet<ReceptionDecision> ReceptionDecisions { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);

    /// <summary>El siguiente número del orden en que STR activa los lotes (Lot.ActivationOrder). Nunca se repite.</summary>
    Task<long> NextLotActivationOrderAsync(CancellationToken ct);
}
