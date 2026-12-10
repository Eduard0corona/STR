using Str.Application.Abstractions;

namespace Str.Integrations.Sizer;

/// <summary>
/// Pide al Sizer los eventos que STR no recibió por callback, por ejemplo mientras estuvo apagado o con el callback
/// bloqueado. Lleva su propio cursor (<see cref="RecoveryCursor"/>): hasta dónde no hay huecos. No sirve el último
/// evento recibido, porque un solo callback lo adelanta por encima de los que faltan. El inbox descarta lo repetido,
/// así que pedir de más no duplica nada.
/// </summary>
public sealed class SizerEventRecovery(ISizerEventGateway gateway, IInbox inbox, SizerEventIngestor ingestor)
{
    private const string Source = SizerEventIngestor.Source;

    /// <summary>Cuántos eventos entregados por el callback se revisan, como máximo, para avanzar el cursor sin pedirlos.</summary>
    public const int DeliveredScanLimit = 5000;

    /// <summary>
    /// Si no hay cursor ni eventos de ese tipo, el cursor empieza en el último id del Sizer: así la recuperación tiene
    /// desde dónde pedir aunque el callback no llegue nunca, sin traer el historial. Va antes de suscribirse: lo que
    /// pase entre los dos pasos lo trae la recuperación. Solo llama al Sizer la primera vez.
    /// </summary>
    public async Task EnsureStartAsync(string eventName, CancellationToken ct)
    {
        if (await CursorAsync(eventName, ct) is not null) return;

        var last = await gateway.GetLastEventIdAsync(eventName, ct);
        await inbox.TryStartRecoveryCursorAsync(Source, eventName, Math.Max(0, last), ct);
    }

    /// <summary>Recupera un tipo de evento. Devuelve cuántos eventos nuevos se guardaron.</summary>
    public async Task<int> RecoverAsync(string eventName, CancellationToken ct)
    {
        var saved = await CursorAsync(eventName, ct);
        if (saved is null) return 0; // Sin punto de partida no hay desde dónde recuperar.

        // Lo que el callback entregó seguido del cursor ya no hay que pedirlo: cada tipo de evento lleva su propio
        // contador consecutivo (prueba del 3 de diciembre). Solo cuenta lo que entró después de la marca del cursor,
        // porque lo anterior puede ser de otra numeración. Si los ids no fueran seguidos, solo se pediría de más.
        var cursor = saved.LastSequence;
        var delivered = await inbox.SequencesReceivedAfterAsync(
            Source, eventName, saved.InboxWatermark, cursor, DeliveredScanLimit, ct);
        foreach (var id in delivered)
        {
            if (id != cursor + 1) break;
            cursor = id;
        }

        var last = await gateway.GetLastEventIdAsync(eventName, ct);
        // Un id negativo es que el Sizer no tiene eventos de ese tipo: no es un reinicio y no hay nada que pedir.
        if (last < 0 || last == cursor)
        {
            if (cursor != saved.LastSequence)
                await inbox.SaveRecoveryCursorAsync(Source, eventName, cursor, moveWatermark: false, ct);
            return 0;
        }

        // Si el Sizer va por detrás del cursor, reinició su numeración: se pide desde el inicio.
        var reset = last < cursor;
        var from = reset ? 0 : cursor;
        var json = await gateway.GetEventsJsonAsync(eventName, from, last, ct);

        // Hasta el cursor todo está en el inbox o pasó antes de la suscripción: ligar esos eventos crearía packs que ya
        // no esperan ningún bin. Se descartan por id porque no se sabe si GetEvents incluye sus extremos (T2). Tras un
        // reinicio de la numeración todo lo que llega es nuevo.
        var added = await ingestor.IngestAsync(json, reset ? null : cursor, ct);

        // El cursor queda en el mayor id que devolvió el Sizer y no en el último que dijo tener: si GetEvents no
        // incluyera su extremo, el cursor no lo saltaría. La marca solo se mueve tras un reinicio, para que la
        // numeración vieja deje de contar como entregada; si se moviera siempre, lo que el callback entrega mientras
        // se espera GetEvents quedaría debajo y la siguiente vez se pediría otra vez.
        if (SizerEventParser.TryParse(json, out var events) && events.Count > 0)
        {
            var highest = events.Max(e => e.Id);
            await inbox.SaveRecoveryCursorAsync(
                Source, eventName, reset ? highest : Math.Max(cursor, highest), moveWatermark: reset, ct);
        }
        return added;
    }

    private async Task<RecoveryCursor?> CursorAsync(string eventName, CancellationToken ct)
    {
        var saved = await inbox.GetRecoveryCursorAsync(Source, eventName, ct);
        if (saved is not null) return saved;

        // Una instalación que ya tenía eventos antes de este cursor empieza en el último recibido, como antes.
        var received = await inbox.GetLastSequenceAsync(Source, eventName, ct);
        if (received is null) return null;
        await inbox.TryStartRecoveryCursorAsync(Source, eventName, received.Value, ct);
        return await inbox.GetRecoveryCursorAsync(Source, eventName, ct);
    }
}
