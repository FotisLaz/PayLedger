using PayLedger.Core.Scheduling;

namespace PayLedger.Core.Outbox;

public sealed record DeliveryRetryPolicy
{
    private readonly ExponentialBackoff _backoff;

    public DeliveryRetryPolicy(int maxAttempts, TimeSpan baseDelay, TimeSpan maxDelay)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);

        MaxAttempts = maxAttempts;
        _backoff = new ExponentialBackoff(baseDelay, maxDelay);
    }

    public int MaxAttempts { get; }

    public TimeSpan BaseDelay => _backoff.BaseDelay;

    public TimeSpan MaxDelay => _backoff.MaxDelay;

    public TimeSpan DelayAfter(int attempt, double jitter) => _backoff.DelayAfter(attempt, jitter);
}