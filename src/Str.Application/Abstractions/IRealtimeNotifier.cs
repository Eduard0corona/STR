namespace Str.Application.Abstractions;

/// <summary>
/// Los avisos se acumulan y se envían con FlushAsync después de confirmar la transacción,
/// para que el dashboard nunca vea un cambio que todavía no está guardado.
/// </summary>
public interface IRealtimeNotifier
{
    void Queue(string eventName, object payload);
    Task FlushAsync(CancellationToken ct);
}
