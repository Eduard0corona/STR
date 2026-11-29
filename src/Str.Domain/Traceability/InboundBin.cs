namespace Str.Domain.Traceability;

public enum InboundBinStatus { Validated, PendingReview, Released, Rejected }

/// <summary>
/// Una lectura de código en recepción. PROVISIONAL: una lectura equivale a un bin,
/// y el peso que llega después se asigna a la lectura más antigua sin peso de la misma estación.
/// </summary>
public sealed class InboundBin
{
    private InboundBin() { }

    public long Id { get; private set; }
    public string Station { get; private set; } = "";
    public string LotCode { get; private set; } = "";
    public long? LotId { get; private set; }
    public Lot? Lot { get; private set; }
    public InboundBinStatus Status { get; private set; }
    public string? ReviewReason { get; private set; }
    public decimal? NetWeightKg { get; private set; }
    public DateTimeOffset ReadAt { get; private set; }
    public DateTimeOffset? WeighedAt { get; private set; }
    public string? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }

    public static InboundBin Validated(string station, Lot lot, DateTimeOffset readAt) => new()
    {
        Station = station,
        LotCode = lot.Code,
        Lot = lot,
        Status = InboundBinStatus.Validated,
        ReadAt = readAt,
    };

    public static InboundBin NeedsReview(string station, string lotCode, string reason, DateTimeOffset readAt) => new()
    {
        Station = station,
        LotCode = lotCode,
        Status = InboundBinStatus.PendingReview,
        ReviewReason = reason,
        ReadAt = readAt,
    };

    public bool CanBeWeighed => Status is InboundBinStatus.Validated or InboundBinStatus.Released;

    public void Release(Lot lot, string user, DateTimeOffset now)
    {
        EnsurePendingReview();
        Lot = lot;
        Status = InboundBinStatus.Released;
        ReviewedBy = user;
        ReviewedAt = now;
    }

    public void Reject(string user, DateTimeOffset now)
    {
        EnsurePendingReview();
        Status = InboundBinStatus.Rejected;
        ReviewedBy = user;
        ReviewedAt = now;
    }

    public void SetWeight(decimal netWeightKg, DateTimeOffset at)
    {
        if (!CanBeWeighed)
            throw new InvalidOperationException($"El bin {Id} no se puede pesar en estado {Status}.");
        NetWeightKg = netWeightKg;
        WeighedAt = at;
    }

    private void EnsurePendingReview()
    {
        if (Status != InboundBinStatus.PendingReview)
            throw new InvalidOperationException($"El bin {Id} no está en revisión (estado {Status}).");
    }
}
