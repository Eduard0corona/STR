namespace Str.Integrations.Sizer;

public sealed record SizerCallOutcome(string Operation, DateTimeOffset At, bool Ok, string? Error);

public sealed record SizerSubscriptionOutcome(string EventName, bool Accepted, DateTimeOffset At);

/// <summary>LastCallbackAt: cuándo llegó lo último que el Sizer mandó por el callback en esta corrida de STR.</summary>
public sealed record SizerStatusSnapshot(
    SizerCallOutcome? LastCall,
    SizerCallOutcome? LastFailure,
    IReadOnlyList<SizerSubscriptionOutcome> Subscriptions,
    DateTimeOffset? LastCallbackAt = null);

/// <summary>
/// Lo último que pasó con el Sizer: cómo terminó la última llamada, qué respondió a cada suscripción y cuándo llegó
/// lo último por el callback. Lo llenan <see cref="SizerCallGate"/>, por donde pasa toda llamada, el worker de
/// suscripción y el endpoint del callback. El dashboard lo lee sin llamar al Sizer, que atiende una petición a la vez.
/// Vive en memoria y empieza vacío en cada arranque de STR.
/// </summary>
public sealed class SizerConnectionStatus(TimeProvider time)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SizerSubscriptionOutcome> _subscriptions = new(StringComparer.Ordinal);
    private SizerCallOutcome? _lastCall;
    private SizerCallOutcome? _lastFailure;
    private DateTimeOffset? _lastCallbackAt;

    public void CallSucceeded(string operation)
    {
        lock (_lock) _lastCall = new SizerCallOutcome(operation, time.GetUtcNow(), true, null);
    }

    public void CallFailed(string operation, Exception error)
    {
        var outcome = new SizerCallOutcome(operation, time.GetUtcNow(), false, error.Message);
        lock (_lock)
        {
            _lastCall = outcome;
            _lastFailure = outcome;
        }
    }

    /// <summary>
    /// El Sizer alcanzó a STR por el callback. El inbox no lo distingue: lo que trae la recuperación con GetEvents
    /// también entra ahí, y con el callback bloqueado los eventos seguirían llegando, solo que con la pausa de la
    /// resuscripción (Sizer:ResubscribeMinutes).
    /// </summary>
    public void CallbackReceived()
    {
        lock (_lock) _lastCallbackAt = time.GetUtcNow();
    }

    public void Subscribed(string eventName, bool accepted)
    {
        lock (_lock) _subscriptions[eventName] = new SizerSubscriptionOutcome(eventName, accepted, time.GetUtcNow());
    }

    public SizerStatusSnapshot Snapshot()
    {
        lock (_lock)
            return new SizerStatusSnapshot(
                _lastCall, _lastFailure, _subscriptions.Values.OrderBy(s => s.EventName).ToList(), _lastCallbackAt);
    }
}
