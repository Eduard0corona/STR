namespace Str.Application.Abstractions;

public sealed record InboxItem(
    long Id, string Source, string MessageKey, string EventType, string Payload, DateTimeOffset ReceivedAt);

/// <summary>En qué va un mensaje del inbox. Abandoned: agotó sus intentos y quedó fuera de la cola.</summary>
public enum InboxState { Pending, Retrying, Abandoned, Processed }

/// <summary>Un mensaje del inbox tal como se guardó, para mostrarlo. Sequence es el consecutivo del origen.</summary>
public sealed record InboxEntry(
    long Id, string EventType, long? Sequence, DateTimeOffset ReceivedAt, DateTimeOffset? ProcessedAt, int Attempts,
    string? LastError, InboxState State, string Payload);

/// <summary>
/// Hasta dónde llegó la recuperación: todo hasta LastSequence ya está en el inbox o no hace falta. InboxWatermark es el
/// mayor id del inbox al crear el cursor o tras un reinicio de la numeración: solo lo que entró después cuenta como
/// entregado.
/// </summary>
public sealed record RecoveryCursor(long LastSequence, long InboxWatermark);

public interface IInbox
{
    /// <summary>
    /// Registra un mensaje entrante. Devuelve false si (source, messageKey) ya existía.
    /// sequence es el consecutivo del origen, si lo tiene; sirve para recuperar eventos perdidos.
    /// </summary>
    Task<bool> TryAddAsync(
        string source, string messageKey, string eventType, string payload, long? sequence, CancellationToken ct);

    /// <summary>
    /// Consecutivo del último mensaje que entró de ese origen y tipo de evento, o null si no hay ninguno.
    /// Es el último recibido y no el mayor: si el origen reinicia su numeración, el mayor se queda en el id viejo.
    /// </summary>
    Task<long?> GetLastSequenceAsync(string source, string eventType, CancellationToken ct);

    /// <summary>Hasta dónde llegó la recuperación de un origen y tipo de evento, o null si todavía no empieza.</summary>
    Task<RecoveryCursor?> GetRecoveryCursorAsync(string source, string eventType, CancellationToken ct);

    /// <summary>Crea el cursor de la recuperación. Solo cuenta el primero: si ya había uno, devuelve false.</summary>
    Task<bool> TryStartRecoveryCursorAsync(string source, string eventType, long lastSequence, CancellationToken ct);

    /// <summary>
    /// Mueve el cursor de la recuperación. Con moveWatermark, también su marca, al mayor id del inbox en ese momento:
    /// solo hace falta cuando el origen reinició su numeración, para que lo anterior deje de contar como entregado.
    /// </summary>
    Task SaveRecoveryCursorAsync(
        string source, string eventType, long lastSequence, bool moveWatermark, CancellationToken ct);

    /// <summary>
    /// Consecutivos de ese origen y tipo mayores que afterSequence, de mensajes que entraron después de la marca,
    /// de menor a mayor y hasta limit.
    /// </summary>
    Task<IReadOnlyList<long>> SequencesReceivedAfterAsync(
        string source, string eventType, long inboxWatermark, long afterSequence, int limit, CancellationToken ct);

    /// <summary>Los últimos mensajes de un origen, del más reciente al más viejo. Solo lectura.</summary>
    Task<IReadOnlyList<InboxEntry>> LatestAsync(string source, string? eventType, int limit, CancellationToken ct);

    /// <summary>El mensaje con esa clave, o null si no existe. Solo lectura.</summary>
    Task<InboxEntry?> FindAsync(string source, string messageKey, CancellationToken ct);
}

/// <summary>
/// Avisa al procesador del inbox que entró un mensaje que alguien espera, para que no aguarde su siguiente vuelta. Lo
/// usa el contrato v1 del PLC, que contesta la validación de un bin en el mismo request (ADR 0019).
/// </summary>
public interface IInboxSignal
{
    void Notify();
}

/// <summary>Procesa los mensajes de un origen. Corre dentro de la misma transacción que marca el mensaje como procesado.</summary>
public interface IInboxHandler
{
    string Source { get; }
    Task HandleAsync(InboxItem item, CancellationToken ct);
}
