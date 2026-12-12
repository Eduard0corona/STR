using System.Globalization;
using System.Text.Json;
using Str.Application.Abstractions;
using Str.Application.Traceability;

namespace Str.Integrations.Plc;

/// <summary>
/// Contrato PROVISIONAL del PLC para la simulación: HTTP con JSON.
/// El protocolo real se define con el mecatrónico; al cambiarlo solo cambia este proyecto.
/// </summary>
public sealed class PlcEvent
{
    /// <summary>Consecutivo o id único que asigna el PLC. Es lo que permite descartar reenvíos.</summary>
    public string? EventId { get; set; }

    /// <summary>LotCodeRead, InboundBinWeighed u OutboundBinWeighed.</summary>
    public string? Type { get; set; }

    public string? Station { get; set; }
    public string? LotCode { get; set; }
    public string? BinCode { get; set; }
    public int? OutletId { get; set; }
    public decimal? WeightKg { get; set; }
    public DateTimeOffset? OccurredAt { get; set; }
}

public static class PlcEventTypes
{
    public const string LotCodeRead = "LotCodeRead";
    public const string InboundBinWeighed = "InboundBinWeighed";
    public const string OutboundBinWeighed = "OutboundBinWeighed";

    public static readonly string[] All = [LotCodeRead, InboundBinWeighed, OutboundBinWeighed];
}

public sealed record PlcIngestResult(bool Accepted, bool Duplicate, string? Error);

public static class PlcJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

public sealed class PlcEventIngestor(IInbox inbox)
{
    public const string Source = "plc";

    public async Task<PlcIngestResult> IngestAsync(string body, CancellationToken ct)
    {
        PlcEvent? e;
        try
        {
            e = JsonSerializer.Deserialize<PlcEvent>(body, PlcJson.Options);
        }
        catch (JsonException ex)
        {
            return new PlcIngestResult(false, false, $"JSON inválido: {ex.Message}");
        }

        if (e is null) return new PlcIngestResult(false, false, "Cuerpo vacío.");
        if (string.IsNullOrWhiteSpace(e.EventId)) return new PlcIngestResult(false, false, "Falta eventId.");
        if (string.IsNullOrWhiteSpace(e.Station)) return new PlcIngestResult(false, false, "Falta station.");
        if (!PlcEventTypes.All.Contains(e.Type))
            return new PlcIngestResult(false, false, $"type debe ser uno de: {string.Join(", ", PlcEventTypes.All)}.");

        var error = e.Type switch
        {
            _ when StorageError(e) is { } unstorable => unstorable,
            PlcEventTypes.LotCodeRead when e.LotCode is null => "Falta lotCode.",
            PlcEventTypes.InboundBinWeighed when e.WeightKg is null => "Falta weightKg.",
            PlcEventTypes.OutboundBinWeighed when string.IsNullOrWhiteSpace(e.BinCode) => "Falta binCode.",
            PlcEventTypes.OutboundBinWeighed when e.OutletId is null => "Falta outletId.",
            _ => null,
        };
        if (error is not null) return new PlcIngestResult(false, false, error);

        long? sequence = long.TryParse(e.EventId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
        var isNew = await inbox.TryAddAsync(Source, $"{e.Station}:{e.EventId}", e.Type!, body, sequence, ct);
        return new PlcIngestResult(true, !isNew, null);
    }

    // Lo que la base no puede guardar se rechaza aquí con 400. Si entrara al inbox, fallaría en cada intento: PostgreSQL
    // no guarda el carácter nulo, y un valor más largo que su columna no cabe. El evento detendría la cola unos 20 s y
    // terminaría abandonado. Los largos son los de las columnas: station en inbound_bins y outbound_bins (50), lotCode
    // y binCode (100), y la clave del inbox «station:eventId» (200).
    private static string? StorageError(PlcEvent e) =>
        Unstorable("station", e.Station, 50)
        ?? Unstorable("eventId", e.EventId, 200 - 50 - 1)
        ?? Unstorable("lotCode", e.LotCode, 100)
        ?? Unstorable("binCode", e.BinCode, 100);

    private static string? Unstorable(string field, string? value, int maxLength) =>
        value is null ? null
        : value.Any(char.IsControl) ? $"{field} no puede llevar caracteres de control."
        : value.Length > maxLength ? $"{field} lleva a lo más {maxLength} caracteres."
        : null;
}

public sealed class PlcInboxHandler(TraceabilityService traceability) : IInboxHandler
{
    public string Source => PlcEventIngestor.Source;

    public Task HandleAsync(InboxItem item, CancellationToken ct)
    {
        var e = JsonSerializer.Deserialize<PlcEvent>(item.Payload, PlcJson.Options)
            ?? throw new InvalidOperationException("Evento de PLC vacío.");
        var at = e.OccurredAt?.ToUniversalTime() ?? item.ReceivedAt;
        var station = e.Station ?? "";

        return e.Type switch
        {
            PlcEventTypes.LotCodeRead =>
                traceability.OnLotCodeReadAsync(station, e.LotCode ?? "", at, ct),
            PlcEventTypes.InboundBinWeighed =>
                traceability.OnInboundBinWeighedAsync(station, e.WeightKg ?? 0m, at, ct),
            PlcEventTypes.OutboundBinWeighed =>
                traceability.OnOutboundBinWeighedAsync(station, e.BinCode ?? "", e.OutletId ?? 0, e.WeightKg, at, ct),
            _ => throw new InvalidOperationException($"Tipo de evento de PLC desconocido: {e.Type}"),
        };
    }
}
