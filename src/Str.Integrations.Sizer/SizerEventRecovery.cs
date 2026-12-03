using Str.Application.Abstractions;

namespace Str.Integrations.Sizer;

/// <summary>
/// Pide al Sizer los eventos que STR no recibió por callback, por ejemplo mientras estuvo apagado.
/// El inbox descarta lo repetido, así que pedir de más no duplica nada.
/// </summary>
public sealed class SizerEventRecovery(ISizerEventGateway gateway, IInbox inbox, SizerEventIngestor ingestor)
{
    /// <summary>Recupera un tipo de evento. Devuelve cuántos eventos nuevos se guardaron.</summary>
    public async Task<int> RecoverAsync(string eventName, CancellationToken ct)
    {
        var cursor = await inbox.GetLastSequenceAsync(SizerEventIngestor.Source, eventName, ct);
        if (cursor is null) return 0; // Primera vez: no hay punto de partida que recuperar.

        var last = await gateway.GetLastEventIdAsync(eventName, ct);
        if (last == cursor) return 0;

        // Si el Sizer va por detrás del cursor, reinició su numeración: se pide desde el inicio.
        var from = last < cursor ? 0 : cursor.Value;
        var json = await gateway.GetEventsJsonAsync(eventName, from, last, ct);
        return await ingestor.IngestAsync(json, ct);
    }
}
