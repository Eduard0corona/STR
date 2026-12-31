using System.Globalization;
using Str.Application.Traceability;

namespace Str.Integrations.Sizer;

public static class SizerPacks
{
    /// <summary>
    /// El pack que describe un PackComplete. El handler lo usa para registrarlo y el panel de eventos para mostrarlo,
    /// así que los dos leen el evento igual.
    /// </summary>
    public static PackCompleted ToPackCompleted(SizerEvent e)
    {
        TryInt(e.Arg("BatchId"), out var batchId);
        TryInt(e.Arg("OutletId"), out var outletId);
        TryInt(e.Arg("PackCount"), out var fruitCount);
        long.TryParse(e.Arg("PackId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var packId);
        var weightKg = DecigramsToKg(e.Arg("PackWeightDecigrams"));

        // Desglose por lote: listas separadas por comas, en el mismo orden.
        var ids = Split(e.Arg("BatchIds"));
        var names = Split(e.Arg("BatchNames"));
        var counts = Split(e.Arg("FruitCounts"));
        var weights = Split(e.Arg("FruitWeightsDecigrams"));

        var lots = new List<PackLotData>();
        for (var i = 0; i < ids.Length; i++)
        {
            if (!TryInt(ids[i], out var id)) continue;
            TryInt(i < counts.Length ? counts[i] : null, out var count);
            lots.Add(new PackLotData(id, i < names.Length ? names[i] : "", count,
                DecigramsToKg(i < weights.Length ? weights[i] : null)));
        }

        // El mismo lote puede venir repetido si cambió el producto o la salida: se suma.
        var merged = lots
            .GroupBy(l => l.SizerBatchId)
            .Select(g => new PackLotData(g.Key, g.First().BatchName, g.Sum(x => x.FruitCount), g.Sum(x => x.WeightKg)))
            .ToList();

        if (merged.Count == 0)
            // Recortado, como los de la lista (Split): con un espacio de más no coincidiría con el lote de STR.
            merged.Add(new PackLotData(batchId, e.Arg("BatchName")?.Trim() ?? "", fruitCount, weightKg));

        return new PackCompleted(
            e.Arg("BatchGuid") ?? "",
            packId,
            outletId,
            e.Arg("OutletName") ?? "",
            e.Arg("ProductName") ?? "",
            fruitCount,
            weightKg,
            merged);
    }

    private static string[] Split(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : value.Split(',', StringSplitOptions.TrimEntries);

    internal static bool TryInt(string? value, out int result) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

    // 1 kg = 10,000 decigramos.
    private static decimal DecigramsToKg(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var dg) ? dg / 10000m : 0m;
}
