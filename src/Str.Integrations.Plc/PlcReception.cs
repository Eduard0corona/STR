using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Str.Application.Abstractions;
using Str.Domain.Traceability;

namespace Str.Integrations.Plc;

/// <summary>Lectura de recepción del contrato v1: <c>{ requestId, station, lotCode, occurredAt, resent? }</c>.</summary>
public sealed class PlcReadRequest
{
    [JsonConverter(typeof(PlcIdConverter))]
    public string? RequestId { get; set; }
    public string? Station { get; set; }
    public string? LotCode { get; set; }
    public DateTimeOffset? OccurredAt { get; set; }

    /// <summary>Viene del CSV del PLC. Se acepta, pero no cambia nada ni cuenta al comparar un request repetido.</summary>
    public bool? Resent { get; set; }
}

/// <summary>Peso de un bin de entrada del contrato v1: trae el requestId de su lectura.</summary>
public sealed class PlcWeightRequest
{
    [JsonConverter(typeof(PlcIdConverter))]
    public string? RequestId { get; set; }
    public string? Station { get; set; }
    [JsonConverter(typeof(PlcIdConverter))]
    public string? ReadRequestId { get; set; }
    public decimal? NetWeightKg { get; set; }
    public DateTimeOffset? OccurredAt { get; set; }
    public bool? Resent { get; set; }
}

/// <summary>La decisión del operador con el botón del panel sobre un bin en revisión (ADR 0023).</summary>
public sealed class PlcDecisionRequest
{
    [JsonConverter(typeof(PlcIdConverter))]
    public string? RequestId { get; set; }
    public string? Station { get; set; }
    [JsonConverter(typeof(PlcIdConverter))]
    public string? ReadRequestId { get; set; }

    /// <summary><c>released</c> (presionó continuar) o <c>rejected</c> (no lo presionó).</summary>
    public string? Decision { get; set; }

    /// <summary>Quién decidió, si el panel lo sabe.</summary>
    public string? Operator { get; set; }

    public DateTimeOffset? OccurredAt { get; set; }
    public bool? Resent { get; set; }
}

/// <summary>Bin de salida del contrato v1: el PLC manda el bin y la salida donde se llenó (M6, 19 de diciembre).</summary>
public sealed class PlcOutboundBinRequest
{
    [JsonConverter(typeof(PlcIdConverter))]
    public string? RequestId { get; set; }
    public string? Station { get; set; }

    /// <summary>
    /// PENDIENTE (M6): se toma como el número de salida del Sizer, y con él se busca el pack. Falta confirmar con el
    /// mecatrónico que el PLC numera igual; si no, hace falta una tabla de equivalencias en la configuración, o el bin
    /// quedaría ligado al pack de otra salida.
    /// </summary>
    public int? OutletId { get; set; }
    public string? BinCode { get; set; }
    public decimal? NetWeightKg { get; set; }
    public DateTimeOffset? OccurredAt { get; set; }
    public bool? Resent { get; set; }
}

public static class PlcV1EventTypes
{
    public const string ReceptionRead = "ReceptionRead";

    /// <summary>
    /// El reenvío desde el CSV (<c>resent</c>) de una lectura que STR ya tenía: el PLC no recibió la respuesta y el
    /// operador aceptó el bin a mano. Va al inbox con su propia clave para que STR lo registre como liberado a mano.
    /// </summary>
    public const string ReceptionReadFromCsv = "ReceptionReadFromCsv";
    public const string ReceptionWeight = "ReceptionWeight";
    public const string ReceptionDecision = "ReceptionDecision";
    public const string OutboundBin = "OutboundBin";
}

public static class PlcDecisions
{
    public const string Released = "released";
    public const string Rejected = "rejected";

    /// <summary>
    /// Lo que manda el PLC en el código cuando no pudo leer (19 de diciembre). Es una lectura fallida, no un lote: si se
    /// buscara como lote quedaría en revisión como «Lote no registrado», y un lote que se llamara así lo validaría.
    /// </summary>
    public const string NoRead = "No read";

    public static bool IsNoRead(string? lotCode) =>
        string.Equals(lotCode?.Trim(), NoRead, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Lo que se contesta al PLC: el código HTTP y el cuerpo en JSON.</summary>
public sealed record PlcReply(int StatusCode, object Body);

/// <summary>
/// La recepción del contrato v1 (ADR 0019, docs/integraciones/plc-contrato-v1.md). Todo pasa por el inbox con la clave
/// «v1:estación:requestId», igual que el contrato provisional: lo único nuevo es que la lectura espera a que el
/// InboxProcessor la procese y contesta la decisión, porque el PLC tiene el bin detenido y le da 5 s a STR (M5). Así se
/// conservan el orden del inbox, una transacción por evento y los avisos a SignalR después del commit.
/// </summary>
public sealed class PlcReception(
    IInbox inbox, IInboxSignal signal, IStrDbContext db, PlcRejections rejections, PlcOptions options, TimeProvider time)
{
    public const string ReadsEndpoint = "POST /integrations/plc/v1/reception/reads";
    public const string ReadStatusEndpoint = "GET /integrations/plc/v1/reception/reads";
    public const string WeightsEndpoint = "POST /integrations/plc/v1/reception/weights";
    public const string DecisionsEndpoint = "POST /integrations/plc/v1/reception/decisions";
    public const string OutboundBinsEndpoint = "POST /integrations/plc/v1/outbound-bins";

    /// <summary>El tope de netWeightKg: lo que cabe en la columna (12 dígitos, 3 decimales).</summary>
    public const decimal MaxWeightKg = 999_999_999.999m;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private const string ReusedId = "El requestId ya se usó con otro contenido: STR no procesó nada.";

    public static string Key(string station, string requestId) => $"v1:{station}:{requestId}";

    // Un requestId no lleva «:» (PlcIds), así que esta clave no choca con la de ningún request.
    public static string CsvKey(string station, string requestId) => $"{Key(station, requestId)}:csv";

    public async Task<PlcReply> ReadAsync(string body, CancellationToken ct)
    {
        var (request, error) = Parse<PlcReadRequest>(body);
        error ??= PlcIds.Check("requestId", request!.RequestId)
            ?? PlcIds.Check("station", request.Station)
            ?? (request.LotCode is null ? "Falta lotCode." : null)
            ?? (request.LotCode!.Length > 100 ? "lotCode lleva a lo más 100 caracteres." : null)
            // PostgreSQL no guarda el carácter nulo: la lectura fallaría en cada intento y detendría la cola del inbox.
            ?? (request.LotCode.Any(char.IsControl) ? "lotCode no puede llevar caracteres de control." : null)
            ?? (request.OccurredAt is null ? "Falta occurredAt." : null);
        if (error is not null || request is null)
            return await RejectAsync(ReadsEndpoint, 400, request?.Station, request?.RequestId, error ?? "Cuerpo vacío.");

        var station = request.Station!;
        var requestId = request.RequestId!;
        var key = Key(station, requestId);
        var isNew = await inbox.TryAddAsync(
            PlcEventIngestor.Source, key, PlcV1EventTypes.ReceptionRead, body, sequence: null, ct);
        if (!isNew && !await StoredIsSameAsync<PlcReadRequest>(key, PlcV1EventTypes.ReceptionRead, request, SameRead, ct))
            return await RejectAsync(ReadsEndpoint, 409, station, requestId, ReusedId);
        // STR ya tenía la lectura, pero el PLC no recibió la respuesta y la mandó al CSV: el CSV solo guarda bins que el
        // operador aceptó (M5), así que su fruta entró a la línea. Se registra aparte, una sola vez, por el inbox.
        if (!isNew && request.Resent == true)
            await inbox.TryAddAsync(PlcEventIngestor.Source, CsvKey(station, requestId),
                PlcV1EventTypes.ReceptionReadFromCsv, body, sequence: null, ct);
        signal.Notify();

        // Un request repetido espera igual: si la primera vez contestó 202, esta vez puede llegar la decisión.
        var deadline = time.GetUtcNow() + TimeSpan.FromMilliseconds(options.DecisionWaitMilliseconds);
        while (true)
        {
            var entry = await inbox.FindAsync(PlcEventIngestor.Source, key, ct);
            var bin = entry?.State == InboxState.Processed ? await FindBinAsync(station, requestId, ct) : null;
            if (bin is not null)
                return new PlcReply(200, new
                {
                    requestId,
                    // Lo mismo que la primera vez: un bin que empezó en revisión guarda su motivo aunque luego se haya
                    // liberado o rechazado. Sin motivo, STR lo validó (o lo habría validado, si llegó del CSV), aunque el
                    // panel lo haya rechazado después.
                    decision = bin.ReviewReason is null ? "valid" : "review",
                    lotCode = bin.LotCode,
                    reason = bin.ReviewReason,
                });
            // Agotó sus intentos (o se procesó sin dejar bin): STR ya no la va a decidir. Un reenvío desde el CSV no
            // puede recibir «pending», o el PLC dejaría el bin detenido esperando algo que no va a llegar.
            if (entry?.State is InboxState.Abandoned or InboxState.Processed)
                return new PlcReply(200, new
                {
                    requestId,
                    decision = "failed",
                    lotCode = request.LotCode,
                    reason = "STR no pudo procesar la lectura tras sus reintentos.",
                });
            if (entry is null || time.GetUtcNow() >= deadline) break;
            await Task.Delay(PollInterval, time, ct);
        }
        return new PlcReply(202, new { requestId, status = "pending" });
    }

    public async Task<PlcReply> ReadStatusAsync(string station, string requestId, CancellationToken ct)
    {
        var error = PlcIds.Check("station", station) ?? PlcIds.Check("requestId", requestId);
        if (error is not null) return await RejectAsync(ReadStatusEndpoint, 400, station, requestId, error);

        var entry = await inbox.FindAsync(PlcEventIngestor.Source, Key(station, requestId), ct);
        if (entry is null || entry.EventType != PlcV1EventTypes.ReceptionRead)
            return new PlcReply(404, new { error = "STR no tiene esa lectura." });

        var bin = entry.State == InboxState.Processed ? await FindBinAsync(station, requestId, ct) : null;
        var status = entry.State switch
        {
            InboxState.Processed when bin is not null => bin.Status switch
            {
                InboundBinStatus.Validated => "valid",
                InboundBinStatus.PendingReview => "review",
                // Para el PLC es un bin liberado; STR lo distingue para contarlos.
                InboundBinStatus.Released or InboundBinStatus.ReleasedFromCsv => "released",
                _ => "rejected",
            },
            // Agotó sus intentos (o se procesó sin dejar bin, que no debería pasar): STR ya no la va a procesar.
            InboxState.Processed or InboxState.Abandoned => "failed",
            _ => "pending",
        };
        return new PlcReply(200, new { requestId, status, decidedAt = bin?.ReviewedAt });
    }

    public async Task<PlcReply> WeightAsync(string body, CancellationToken ct)
    {
        var (request, error) = Parse<PlcWeightRequest>(body);
        error ??= PlcIds.Check("requestId", request!.RequestId)
            ?? PlcIds.Check("station", request.Station)
            ?? PlcIds.Check("readRequestId", request.ReadRequestId)
            ?? request.NetWeightKg switch
            {
                null => "Falta netWeightKg.",
                <= 0 => "netWeightKg tiene que ser mayor que 0.",
                > MaxWeightKg => "netWeightKg es demasiado grande.",
                _ => null,
            }
            ?? (request.OccurredAt is null ? "Falta occurredAt." : null);
        if (error is not null || request is null)
            return await RejectAsync(WeightsEndpoint, 400, request?.Station, request?.RequestId, error ?? "Cuerpo vacío.");

        var key = Key(request.Station!, request.RequestId!);
        var isNew = await inbox.TryAddAsync(
            PlcEventIngestor.Source, key, PlcV1EventTypes.ReceptionWeight, body, sequence: null, ct);
        if (!isNew && !await StoredIsSameAsync<PlcWeightRequest>(key, PlcV1EventTypes.ReceptionWeight, request, SameWeight, ct))
            return await RejectAsync(WeightsEndpoint, 409, request.Station, request.RequestId, ReusedId);
        signal.Notify();
        return new PlcReply(200, new { requestId = request.RequestId, accepted = true, duplicate = !isNew });
    }

    public async Task<PlcReply> DecisionAsync(string body, CancellationToken ct)
    {
        var (request, error) = Parse<PlcDecisionRequest>(body);
        error ??= PlcIds.Check("requestId", request!.RequestId)
            ?? PlcIds.Check("station", request.Station)
            ?? PlcIds.Check("readRequestId", request.ReadRequestId)
            ?? (request.Decision is PlcDecisions.Released or PlcDecisions.Rejected
                ? null
                : $"decision es {PlcDecisions.Released} o {PlcDecisions.Rejected}.")
            ?? (request.Operator is { } op && (op.Length > 100 || op.Any(char.IsControl))
                ? "operator lleva a lo más 100 caracteres, sin caracteres de control."
                : null)
            ?? (request.OccurredAt is null ? "Falta occurredAt." : null);
        if (error is not null || request is null)
            return await RejectAsync(DecisionsEndpoint, 400, request?.Station, request?.RequestId, error ?? "Cuerpo vacío.");

        return await AcceptAsync(DecisionsEndpoint, request.Station!, request.RequestId!, PlcV1EventTypes.ReceptionDecision,
            body, request, SameDecision, ct);
    }

    public async Task<PlcReply> OutboundBinAsync(string body, CancellationToken ct)
    {
        var (request, error) = Parse<PlcOutboundBinRequest>(body);
        error ??= PlcIds.Check("requestId", request!.RequestId)
            ?? PlcIds.Check("station", request.Station)
            // La estación del bin de salida cabe en 50 (outbound_bins); si no cupiera, fallaría en cada intento.
            ?? (request.Station!.Length > 50 ? "station lleva a lo más 50 caracteres en un bin de salida." : null)
            ?? (request.OutletId is > 0 ? null : "outletId es un número mayor que 0.")
            ?? (string.IsNullOrWhiteSpace(request.BinCode) ? "Falta binCode." : null)
            ?? (request.BinCode!.Length > 100 || request.BinCode.Any(char.IsControl)
                ? "binCode lleva a lo más 100 caracteres, sin caracteres de control."
                : null)
            ?? request.NetWeightKg switch
            {
                null => null,
                <= 0 => "netWeightKg tiene que ser mayor que 0.",
                > MaxWeightKg => "netWeightKg es demasiado grande.",
                _ => null,
            }
            ?? (request.OccurredAt is null ? "Falta occurredAt." : null);
        if (error is not null || request is null)
            return await RejectAsync(OutboundBinsEndpoint, 400, request?.Station, request?.RequestId, error ?? "Cuerpo vacío.");

        return await AcceptAsync(OutboundBinsEndpoint, request.Station!, request.RequestId!, PlcV1EventTypes.OutboundBin,
            body, request, SameOutboundBin, ct);
    }

    // Guarda en el inbox y contesta sin esperar: ni la decisión ni el bin de salida tienen algo que devolverle al PLC.
    private async Task<PlcReply> AcceptAsync<T>(string endpoint, string station, string requestId, string eventType,
        string body, T request, Func<T, T, bool> same, CancellationToken ct) where T : class
    {
        var key = Key(station, requestId);
        var isNew = await inbox.TryAddAsync(PlcEventIngestor.Source, key, eventType, body, sequence: null, ct);
        if (!isNew && !await StoredIsSameAsync(key, eventType, request, same, ct))
            return await RejectAsync(endpoint, 409, station, requestId, ReusedId);
        signal.Notify();
        return new PlcReply(200, new { requestId, accepted = true, duplicate = !isNew });
    }

    private static bool SameDecision(PlcDecisionRequest a, PlcDecisionRequest b) =>
        a.Station == b.Station && a.RequestId == b.RequestId && a.ReadRequestId == b.ReadRequestId
        && a.Decision == b.Decision && a.Operator == b.Operator && a.OccurredAt == b.OccurredAt;

    private static bool SameOutboundBin(PlcOutboundBinRequest a, PlcOutboundBinRequest b) =>
        a.Station == b.Station && a.RequestId == b.RequestId && a.OutletId == b.OutletId && a.BinCode == b.BinCode
        && a.NetWeightKg == b.NetWeightKg && a.OccurredAt == b.OccurredAt;

    // Un requestId repetido es un reenvío solo si trae lo mismo. Si el PLC reiniciara su numeración (M3), un bin nuevo
    // llegaría con un id ya usado: tomarlo por reenvío perdería la lectura y le contestaría la decisión de otro bin.
    // Se comparan los campos y no el texto, que puede cambiar de orden o de espacios; resent no cuenta.
    private async Task<bool> StoredIsSameAsync<T>(
        string key, string eventType, T request, Func<T, T, bool> same, CancellationToken ct) where T : class
    {
        var stored = await inbox.FindAsync(PlcEventIngestor.Source, key, ct);
        if (stored is null || stored.EventType != eventType) return false;
        var (previous, error) = Parse<T>(stored.Payload);
        return error is null && same(previous!, request);
    }

    private static bool SameRead(PlcReadRequest a, PlcReadRequest b) =>
        a.Station == b.Station && a.RequestId == b.RequestId && a.LotCode == b.LotCode && a.OccurredAt == b.OccurredAt;

    private static bool SameWeight(PlcWeightRequest a, PlcWeightRequest b) =>
        a.Station == b.Station && a.RequestId == b.RequestId && a.ReadRequestId == b.ReadRequestId
        && a.NetWeightKg == b.NetWeightKg && a.OccurredAt == b.OccurredAt;

    private Task<InboundBin?> FindBinAsync(string station, string requestId, CancellationToken ct) =>
        db.InboundBins.AsNoTracking().FirstOrDefaultAsync(b => b.Station == station && b.RequestId == requestId, ct);

    private async Task<PlcReply> RejectAsync(string endpoint, int statusCode, string? station, string? requestId, string reason)
    {
        await rejections.RecordAsync(endpoint, statusCode, station, requestId, reason);
        return new PlcReply(statusCode, new { error = reason });
    }

    private static (T? Value, string? Error) Parse<T>(string body) where T : class
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(body, PlcJson.V1Options);
            return value is null ? (null, "Cuerpo vacío.") : (value, null);
        }
        catch (JsonException ex)
        {
            return (null, $"JSON inválido: {ex.Message}");
        }
    }
}
