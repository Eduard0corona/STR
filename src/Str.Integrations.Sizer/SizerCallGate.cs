namespace Str.Integrations.Sizer;

/// <summary>
/// Paso único hacia el Sizer. Su API atiende una petición a la vez y bloquea la pantalla del operador mientras
/// responde, y pide no bajar de 5 segundos entre llamadas. Por eso todas las llamadas de STR pasan por aquí: una a la
/// vez, y la siguiente sale cuando pasó <see cref="MinInterval"/> desde que terminó la anterior.
/// Es un singleton que comparten los clientes de SizerService y de SizerEventService, porque los dos son el mismo Sizer.
/// </summary>
public sealed class SizerCallGate
{
    /// <summary>El mínimo que pide la API del Sizer. La configuración puede alargarlo, no acortarlo.</summary>
    public static readonly TimeSpan ApiMinimum = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly TimeProvider _time;
    private readonly SizerConnectionStatus? _status;
    private long? _lastEnd;

    public SizerCallGate(TimeSpan minInterval, TimeProvider time, SizerConnectionStatus? status = null)
    {
        if (minInterval < ApiMinimum)
            throw new ArgumentOutOfRangeException(nameof(minInterval), minInterval,
                $"La API del Sizer pide al menos {ApiMinimum.TotalSeconds} s entre llamadas.");
        MinInterval = minInterval;
        _time = time;
        _status = status;
    }

    public static SizerCallGate FromOptions(SizerOptions options, TimeProvider time, SizerConnectionStatus? status = null) =>
        new(TimeSpan.FromSeconds(options.MinSecondsBetweenCalls), time, status);

    public TimeSpan MinInterval { get; }

    /// <summary>Espera su turno y la pausa que falte, y luego hace la llamada completa (petición y respuesta).</summary>
    public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct) =>
        RunAsync("llamada", call, ct);

    /// <summary>
    /// Igual que <see cref="RunAsync{T}(Func{CancellationToken, Task{T}}, CancellationToken)"/>, y además deja en
    /// <see cref="SizerConnectionStatus"/> cómo terminó la llamada, con el nombre del método del Sizer.
    /// </summary>
    public async Task<T> RunAsync<T>(string operation, Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            if (_lastEnd is { } end)
            {
                var wait = MinInterval - _time.GetElapsedTime(end);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, _time, ct);
            }

            try
            {
                var result = await call(ct);
                _status?.CallSucceeded(operation);
                return result;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Que STR se esté apagando no es una falla del Sizer.
                _status?.CallFailed(operation, ex);
                throw;
            }
            finally
            {
                // También cuenta una llamada que falló: el Sizer pudo haberla atendido.
                _lastEnd = _time.GetTimestamp();
            }
        }
        finally
        {
            _one.Release();
        }
    }
}
