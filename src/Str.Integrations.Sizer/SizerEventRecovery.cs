using Str.Application.Abstractions;

namespace Str.Integrations.Sizer;

/// <summary>
/// Pide al Sizer los eventos que STR no recibió por callback, por ejemplo mientras estuvo apagado o con el callback
/// bloqueado. Lleva su propio cursor (<see cref="RecoveryCursor"/>): hasta dónde no hay huecos. No sirve el último
/// evento recibido, porque un solo callback lo adelanta por encima de los que faltan. El inbox descarta lo repetido,
/// así que pedir de más no duplica nada.
/// </summary>
public sealed class SizerEventRecovery
{
    private const string Source = SizerEventIngestor.Source;

    /// <summary>Cuántos ids se piden por llamada a GetEvents si la configuración no dice otra cosa (Sizer:RecoveryBatchSize).</summary>
    public const int DefaultBatchSize = 200;

    /// <summary>Con menos, cada tramo avanza muy poco; con 1 no avanzaría (cada tramo empieza en el último id del anterior).</summary>
    public const int MinBatchSize = 10;

    private readonly ISizerEventGateway gateway;
    private readonly IInbox inbox;
    private readonly SizerEventIngestor ingestor;
    private readonly int batchSize;

    public SizerEventRecovery(
        ISizerEventGateway gateway, IInbox inbox, SizerEventIngestor ingestor, int batchSize = DefaultBatchSize)
    {
        if (batchSize < MinBatchSize)
            throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize,
                $"Sizer:RecoveryBatchSize tiene que ser de al menos {MinBatchSize}.");
        this.gateway = gateway;
        this.inbox = inbox;
        this.ingestor = ingestor;
        this.batchSize = batchSize;
    }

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
    /// <param name="onBatch">
    /// Cuántos eventos nuevos guardó cada tramo, en cuanto se guardan. Si un tramo posterior falla, lo de los anteriores
    /// ya está en el inbox: quien llama lo sabe por aquí aunque RecoverAsync termine con la excepción.
    /// </param>
    public async Task<int> RecoverAsync(string eventName, CancellationToken ct, Action<int>? onBatch = null)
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
        var window = (long)batchSize;
        var added = 0;

        // Por tramos de batchSize ids, guardando el cursor tras cada uno: una sola llamada con todo el hueco de una caída
        // larga puede pasar del timeout del cliente (15 s) y bloquea la pantalla del operador mientras el Sizer responde.
        // Si un tramo falla, lo anterior ya quedó guardado y la siguiente sincronización sigue desde ahí.
        while (true)
        {
            var to = Math.Min(last, from + window);
            var json = await gateway.GetEventsJsonAsync(eventName, from, to, ct);

            // Hasta el cursor todo está en el inbox o pasó antes de la suscripción: ligar esos eventos crearía packs que
            // ya no esperan ningún bin. Se descartan por id porque no se sabe si GetEvents incluye sus extremos (T2). Tras
            // un reinicio de la numeración todo lo que llega es nuevo.
            var batchAdded = await ingestor.IngestAsync(json, reset ? null : cursor, ct);
            added += batchAdded;
            onBatch?.Invoke(batchAdded);

            // Una respuesta que no se pudo leer se guarda para revisarla, pero no mueve el cursor.
            if (!SizerEventParser.TryParse(json, out var events)) break;
            long? highest = events.Count > 0 ? events.Max(e => e.Id) : null;

            // El cursor queda en el mayor id que devolvió el Sizer, nunca en el extremo del tramo: no se sabe si GetEvents
            // incluye sus extremos (T2), ni si recorta una respuesta larga, y un tramo que vino incompleto o vacío por un
            // error pasajero no puede saltar ids que nadie vio. El siguiente tramo empieza en ese id.
            if (highest is not { } next || (!reset && next <= cursor))
            {
                // Nada nuevo: puede ser un salto en la numeración más largo que el tramo, o una respuesta vacía pasajera.
                // Se vuelve a pedir desde el mismo cursor con el doble de ids: un salto se cruza en pocas llamadas, y lo
                // que vino vacío se vuelve a cubrir. Con todo el hueco pedido y nada nuevo, se detiene hasta la siguiente
                // sincronización.
                if (to >= last) break;
                window *= 2;
                continue;
            }

            // La marca solo se mueve tras un reinicio, para que la numeración vieja deje de contar como entregada; si se
            // moviera siempre, lo que el callback entrega mientras se espera GetEvents quedaría debajo y la siguiente vez
            // se pediría otra vez.
            await inbox.SaveRecoveryCursorAsync(Source, eventName, next, moveWatermark: reset, ct);
            cursor = next;
            reset = false;
            window = batchSize;
            // El último tramo también puede venir recortado: se sigue hasta llegar al último id, o hasta un tramo sin nada
            // nuevo (con T2, el que pide solo hasta el extremo que GetEvents no devuelve).
            if (cursor >= last) break;
            from = cursor;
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
