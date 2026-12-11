using Str.Application.Abstractions;

namespace Str.Infrastructure.Messaging;

/// <summary>
/// Despierta al InboxProcessor cuando un request espera su resultado. Sin él, el procesador revisa la cola cada segundo
/// cuando no hay nada, y ese segundo se comería parte de los 5 s que el PLC le da a STR para validar un bin.
/// </summary>
public sealed class InboxSignal : IInboxSignal
{
    // A lo más un aviso pendiente: varios Notify seguidos despiertan una vez, y el procesador vacía la cola completa.
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Notify()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Ya había un aviso pendiente.
        }
    }

    /// <summary>Espera un aviso o el tiempo indicado, lo que pase primero. Devuelve true si llegó un aviso.</summary>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);
}
