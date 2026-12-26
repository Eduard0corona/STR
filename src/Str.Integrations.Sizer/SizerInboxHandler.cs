using Str.Application.Abstractions;
using Str.Application.Traceability;

namespace Str.Integrations.Sizer;

/// <summary>Traduce los eventos del Sizer a las operaciones de trazabilidad.</summary>
public sealed class SizerInboxHandler(TraceabilityService traceability, IRealtimeNotifier notifier) : IInboxHandler
{
    public const string SourceName = SizerEventIngestor.Source;

    public string Source => SourceName;

    public async Task HandleAsync(InboxItem item, CancellationToken ct)
    {
        var e = item.EventType == SizerEventIngestor.UnparsedType ? null : SizerEventParser.ParseSingle(item.Payload);

        if (e is not null)
        {
            if (Is(e, "PackComplete"))
            {
                await traceability.OnPackCompleteAsync(SizerPacks.ToPackCompleted(e), item.ReceivedAt, ct);
            }
            else if (Is(e, "BatchChange") && SizerPacks.TryInt(e.Arg("BatchId"), out var batchId))
            {
                Guid? guid = Guid.TryParse(e.Arg("BatchGuid"), out var g) ? g : null;
                await traceability.OnBatchChangedAsync(batchId, guid, item.ReceivedAt, ct);
            }
        }

        // Para todos, sin el cuerpo: muchos eventos no tocan packs ni lotes (un PackComplete de una salida de caja, uno
        // repetido, BatchStageChanged) y no mandan su propio «changed», pero sí cambian lo que Operación muestra, como los
        // eventos en cola. El cuerpo va aparte, solo al grupo técnico (SignalRNotifier.TechnicalEvents).
        notifier.Queue("changed", new { kind = "sizer" });
        notifier.Queue("sizerEvent", new
        {
            item.Id,
            item.EventType,
            item.ReceivedAt,
            item.Payload,
        });
    }

    private static bool Is(SizerEvent e, string name) =>
        string.Equals(e.EventName, name, StringComparison.OrdinalIgnoreCase);
}
