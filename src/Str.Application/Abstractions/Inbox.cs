namespace Str.Application.Abstractions;

public sealed record InboxItem(
    long Id, string Source, string MessageKey, string EventType, string Payload, DateTimeOffset ReceivedAt);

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
}

/// <summary>Procesa los mensajes de un origen. Corre dentro de la misma transacción que marca el mensaje como procesado.</summary>
public interface IInboxHandler
{
    string Source { get; }
    Task HandleAsync(InboxItem item, CancellationToken ct);
}
