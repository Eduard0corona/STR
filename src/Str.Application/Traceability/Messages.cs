namespace Str.Application.Traceability;

public sealed record PackLotData(int SizerBatchId, string BatchName, int FruitCount, decimal WeightKg);

public sealed record PackCompleted(
    string BatchGuid,
    long PackId,
    int OutletId,
    string OutletName,
    string ProductName,
    int FruitCount,
    decimal WeightKg,
    IReadOnlyList<PackLotData> Lots);
