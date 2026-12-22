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

/// <summary>Station y EventId van cuando se pudieron leer, también en un rechazo, para mostrarlo en la vista Técnico.</summary>
public sealed record PlcIngestResult(bool Accepted, bool Duplicate, string? Error, string? Station = null, string? EventId = null);

public static class PlcJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Las del contrato v1: además, toda hora tiene que traer su zona (<see cref="PlcZonedTimeConverter"/>).</summary>
    public static readonly JsonSerializerOptions V1Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new PlcZonedTimeConverter() },
    };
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
        if (string.IsNullOrWhiteSpace(e.EventId)) return new PlcIngestResult(false, false, "Falta eventId.", e.Station);
        if (string.IsNullOrWhiteSpace(e.Station)) return new PlcIngestResult(false, false, "Falta station.", null, e.EventId);
        if (!PlcEventTypes.All.Contains(e.Type))
            return new PlcIngestResult(false, false, $"type debe ser uno de: {string.Join(", ", PlcEventTypes.All)}.",
                e.Station, e.EventId);

        var error = e.Type switch
        {
            _ when StorageError(e) is { } unstorable => unstorable,
            PlcEventTypes.LotCodeRead when e.LotCode is null => "Falta lotCode.",
            PlcEventTypes.InboundBinWeighed when e.WeightKg is null => "Falta weightKg.",
            PlcEventTypes.OutboundBinWeighed when string.IsNullOrWhiteSpace(e.BinCode) => "Falta binCode.",
            PlcEventTypes.OutboundBinWeighed when e.OutletId is null => "Falta outletId.",
            _ => null,
        };
        if (error is not null) return new PlcIngestResult(false, false, error, e.Station, e.EventId);

        long? sequence = long.TryParse(e.EventId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
        var isNew = await inbox.TryAddAsync(Source, $"{e.Station}:{e.EventId}", e.Type!, body, sequence, ct);
        return new PlcIngestResult(true, !isNew, null);
    }

    // Lo que la base no puede guardar se rechaza aquí con 400. Si entrara al inbox, fallaría en cada intento: PostgreSQL
    // no guarda el carácter nulo, y un valor más largo que su columna no cabe. El evento detendría la cola unos 20 s y
    // terminaría abandonado. Los largos son los de las columnas: station en outbound_bins (50; inbound_bins admite 64),
    // lotCode y binCode (100), y la clave del inbox «station:eventId» (200). El peso va en numeric(12,3).
    private static string? StorageError(PlcEvent e) =>
        Unstorable("station", e.Station, 50)
        ?? Unstorable("eventId", e.EventId, 200 - 50 - 1)
        ?? Unstorable("lotCode", e.LotCode, 100)
        ?? Unstorable("binCode", e.BinCode, 100)
        ?? (e.WeightKg is { } kg && Math.Abs(kg) > PlcReception.MaxWeightKg
            ? $"weightKg no cabe: va de -{PlcReception.MaxWeightKg} a {PlcReception.MaxWeightKg}."
            : null);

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
        // Contrato v1: el endpoint ya validó cada campo antes de guardarlo en el inbox.
        if (item.EventType == PlcV1EventTypes.ReceptionRead)
        {
            var read = JsonSerializer.Deserialize<PlcReadRequest>(item.Payload, PlcJson.V1Options)
                ?? throw new InvalidOperationException("Lectura de PLC vacía.");
            // Una lectura fallida llega como «No read»: para STR es un código vacío, y el bin queda en revisión.
            var lotCode = PlcDecisions.IsNoRead(read.LotCode) ? "" : read.LotCode!;
            // resent: la lectura viene del CSV del PLC. Como el inbox descarta un reenvío de lo que ya tiene, aquí solo
            // llega una lectura que STR no había recibido: el operador dejó pasar el bin mientras STR estaba caído.
            return traceability.OnLotCodeReadAsync(read.Station!, lotCode, read.OccurredAt!.Value.ToUniversalTime(),
                read.RequestId, resentFromCsv: read.Resent == true, ct);
        }
        if (item.EventType == PlcV1EventTypes.ReceptionReadFromCsv)
        {
            var read = JsonSerializer.Deserialize<PlcReadRequest>(item.Payload, PlcJson.V1Options)
                ?? throw new InvalidOperationException("Lectura de PLC vacía.");
            return traceability.OnStoredReadResentFromCsvAsync(
                read.Station!, read.RequestId!, read.OccurredAt!.Value.ToUniversalTime(), ct);
        }
        if (item.EventType == PlcV1EventTypes.ReceptionDecision)
        {
            var decision = JsonSerializer.Deserialize<PlcDecisionRequest>(item.Payload, PlcJson.V1Options)
                ?? throw new InvalidOperationException("Decisión de PLC vacía.");
            return traceability.OnOperatorDecisionAsync(
                decision.Station!, decision.ReadRequestId!, decision.Decision == PlcDecisions.Released,
                string.IsNullOrWhiteSpace(decision.Operator) ? null : decision.Operator.Trim(),
                decision.OccurredAt!.Value.ToUniversalTime(), item.MessageKey, ct);
        }
        if (item.EventType == PlcV1EventTypes.OutboundBin)
        {
            var bin = JsonSerializer.Deserialize<PlcOutboundBinRequest>(item.Payload, PlcJson.V1Options)
                ?? throw new InvalidOperationException("Bin de salida de PLC vacío.");
            return traceability.OnOutboundBinWeighedAsync(
                bin.Station!, bin.BinCode!, bin.OutletId!.Value, bin.NetWeightKg,
                bin.OccurredAt!.Value.ToUniversalTime(), ct);
        }
        if (item.EventType == PlcV1EventTypes.ReceptionWeight)
        {
            var weight = JsonSerializer.Deserialize<PlcWeightRequest>(item.Payload, PlcJson.V1Options)
                ?? throw new InvalidOperationException("Peso de PLC vacío.");
            return traceability.OnInboundWeightForReadAsync(
                weight.Station!, weight.ReadRequestId!, weight.NetWeightKg!.Value,
                weight.OccurredAt!.Value.ToUniversalTime(), item.MessageKey, ct);
        }

        var e = JsonSerializer.Deserialize<PlcEvent>(item.Payload, PlcJson.Options)
            ?? throw new InvalidOperationException("Evento de PLC vacío.");
        var at = e.OccurredAt?.ToUniversalTime() ?? item.ReceivedAt;
        var station = e.Station ?? "";

        return e.Type switch
        {
            PlcEventTypes.LotCodeRead =>
                traceability.OnLotCodeReadAsync(station, e.LotCode ?? "", at, ct),
            PlcEventTypes.InboundBinWeighed =>
                traceability.OnInboundBinWeighedAsync(station, e.WeightKg ?? 0m, at, item.MessageKey, ct),
            PlcEventTypes.OutboundBinWeighed =>
                traceability.OnOutboundBinWeighedAsync(station, e.BinCode ?? "", e.OutletId ?? 0, e.WeightKg, at, ct),
            _ => throw new InvalidOperationException($"Tipo de evento de PLC desconocido: {e.Type}"),
        };
    }
}
