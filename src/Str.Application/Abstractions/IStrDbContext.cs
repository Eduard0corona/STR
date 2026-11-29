using Microsoft.EntityFrameworkCore;
using Str.Domain.Traceability;

namespace Str.Application.Abstractions;

public interface IStrDbContext
{
    DbSet<Lot> Lots { get; }
    DbSet<InboundBin> InboundBins { get; }
    DbSet<Pack> Packs { get; }
    DbSet<OutboundBin> OutboundBins { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);
}
