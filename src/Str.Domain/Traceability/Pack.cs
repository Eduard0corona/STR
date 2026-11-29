namespace Str.Domain.Traceability;

/// <summary>Un PackComplete del Sizer: lo que el Sizer entregó a una salida. En bin fillers equivale a un bin lleno.</summary>
public sealed class Pack
{
    public long Id { get; set; }
    public string SizerBatchGuid { get; set; } = "";
    public long SizerPackId { get; set; }
    public int OutletId { get; set; }
    public string OutletName { get; set; } = "";
    public string ProductName { get; set; } = "";
    public int FruitCount { get; set; }
    public decimal SizerWeightKg { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }

    /// <summary>Un pack puede traer fruta de varios lotes justo después de un corte.</summary>
    public List<PackLot> Lots { get; set; } = [];

    public OutboundBin? OutboundBin { get; set; }
}

public sealed class PackLot
{
    public long Id { get; set; }
    public long PackId { get; set; }
    public int SizerBatchId { get; set; }
    public string BatchName { get; set; } = "";
    public int FruitCount { get; set; }
    public decimal WeightKg { get; set; }
}
