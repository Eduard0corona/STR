namespace Str.Application.Abstractions;

public sealed record InboxItem(
    long Id, string Source, string MessageKey, string EventType, string Payload, DateTimeOffset ReceivedAt);

/// <summary>En qué va un mensaje del inbox. Abandoned: agotó sus intentos y quedó fuera de la cola.</summary>
public enum InboxState { Pending, Retrying, Abandoned, Processed }

/// <summary>Un mensaje del inbox tal como se guardó, para mostrarlo. Sequence es el consecutivo del origen.</summary>
public sealed record InboxEntry(
    long Id, string EventType, long? Sequence, DateTimeOffset ReceivedAt, DateTimeOffset? ProcessedAt, int Attempts,
    string? LastError, InboxState State, string Payload);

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

    /// <summary>
    /// Desde qué consecutivo recuperar un origen y tipo de evento mientras no ha llegado ninguno, o null si no se ha
    /// guardado. Una vez que llega uno, la recuperación sigue desde <see cref="GetLastSequenceAsync"/>.
    /// </summary>
    Task<long?> GetRecoveryStartAsync(string source, string eventType, CancellationToken ct);

    /// <summary>Guarda el punto de partida de la recuperación. Solo cuenta el primero: si ya había uno, devuelve false.</summary>
    Task<bool> TrySetRecoveryStartAsync(string source, string eventType, long start, CancellationToken ct);

    /// <summary>Los últimos mensajes de un origen, del más reciente al más viejo. Solo lectura.</summary>
    Task<IReadOnlyList<InboxEntry>> LatestAsync(string source, string? eventType, int limit, CancellationToken ct);
}

/// <summary>Procesa los mensajes de un origen. Corre dentro de la misma transacción que marca el mensaje como procesado.</summary>
public interface IInboxHandler
{
    string Source { get; }
    Task HandleAsync(InboxItem item, CancellationToken ct);
}
