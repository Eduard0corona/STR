using Str.Application.Abstractions;

namespace Str.Integrations.Sizer;

/// <summary>
/// Pide al Sizer los eventos que STR no recibió por callback, por ejemplo mientras estuvo apagado o con el callback
/// bloqueado. El inbox descarta lo repetido, así que pedir de más no duplica nada.
/// </summary>
public sealed class SizerEventRecovery(ISizerEventGateway gateway, IInbox inbox, SizerEventIngestor ingestor)
{
    private const string Source = SizerEventIngestor.Source;

    /// <summary>
    /// Si STR no tiene ningún evento de ese tipo ni punto de partida, guarda como punto de partida el último id del
    /// Sizer. Sin él, la recuperación no tendría desde dónde pedir hasta que llegara algo por el callback, y con el
    /// callback bloqueado no entraría nada. Va antes de suscribirse: lo que pase entre los dos pasos lo trae la
    /// recuperación. Solo llama al Sizer la primera vez.
    /// </summary>
    public async Task EnsureStartAsync(string eventName, CancellationToken ct)
    {
        if (await inbox.GetLastSequenceAsync(Source, eventName, ct) is not null) return;
        if (await inbox.GetRecoveryStartAsync(Source, eventName, ct) is not null) return;

        var last = await gateway.GetLastEventIdAsync(eventName, ct);
        await inbox.TrySetRecoveryStartAsync(Source, eventName, Math.Max(0, last), ct);
    }

    /// <summary>Recupera un tipo de evento. Devuelve cuántos eventos nuevos se guardaron.</summary>
    public async Task<int> RecoverAsync(string eventName, CancellationToken ct)
    {
        var received = await inbox.GetLastSequenceAsync(Source, eventName, ct);
        // Mientras no haya llegado ninguno, se recupera desde el punto de partida de la primera suscripción.
        var start = received is null ? await inbox.GetRecoveryStartAsync(Source, eventName, ct) : null;
        var cursor = received ?? start;
        if (cursor is null) return 0; // Sin punto de partida no hay desde dónde recuperar.

        var last = await gateway.GetLastEventIdAsync(eventName, ct);
        // Un id negativo es que el Sizer no tiene eventos de ese tipo: no es un reinicio y no hay nada que pedir.
        if (last < 0 || last == cursor) return 0;

        // Si el Sizer va por detrás del cursor, reinició su numeración: se pide desde el inicio.
        var reset = last < cursor;
        var from = reset ? 0 : cursor.Value;
        var json = await gateway.GetEventsJsonAsync(eventName, from, last, ct);

        // El evento del punto de partida y los anteriores pasaron antes de la suscripción: ligarlos crearía packs que
        // ya no esperan ningún bin. Se descartan por id porque no se sabe si GetEvents incluye sus extremos (T2).
        // Tras un reinicio de la numeración todo lo que llega es nuevo.
        return await ingestor.IngestAsync(json, start is not null && !reset ? start : null, ct);
    }
}
