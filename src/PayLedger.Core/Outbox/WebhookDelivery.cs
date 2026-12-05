using PayLedger.Core.Ledger;

namespace PayLedger.Core.Outbox;

// One outbox message on its way to one subscription. Retry and dead-letter state live here, so a subscriber that is
// down only delays its own deliveries.
public sealed class WebhookDelivery
{
    public const int MaxErrorLength = 500;

    private WebhookDelivery()
    {
    }

    private WebhookDelivery(Guid id, Guid outboxMessageId, Guid subscriptionId, DateTimeOffset now)
    {
        Id = id;
        OutboxMessageId = outboxMessageId;
        SubscriptionId = subscriptionId;
        Status = WebhookDeliveryStatus.Pending;
        NextAttemptAt = now;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }

    public Guid OutboxMessageId { get; private set; }

    public Guid SubscriptionId { get; private set; }

    public WebhookDeliveryStatus Status { get; private set; }

    // Counted when an attempt is claimed, not when it ends, so a delivery that kills the dispatcher still runs out.
    public int Attempts { get; private set; }

    // When the next attempt is due. A claim moves it forward by the lease, so a dead dispatcher's claim expires.
    public DateTimeOffset NextAttemptAt { get; private set; }

    // Changes on every claim, so a dispatcher whose lease ran out can't record a result over the new holder's.
    public Guid? LockToken { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public static WebhookDelivery Create(Guid outboxMessageId, Guid subscriptionId, TimeProvider timeProvider)
    {
        if (outboxMessageId == Guid.Empty)
        {
            throw new ArgumentException("Outbox message id cannot be empty.", nameof(outboxMessageId));
        }

        if (subscriptionId == Guid.Empty)
        {
            throw new ArgumentException("Subscription id cannot be empty.", nameof(subscriptionId));
        }

        var now = UtcClock.Now(timeProvider);
        return new WebhookDelivery(Guid.CreateVersion7(now), outboxMessageId, subscriptionId, now);
    }

    // The dispatcher claims in one set-based SQL statement that makes this same change. This is the rule it follows.
    public void Claim(Guid token, TimeSpan lease, TimeProvider timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lease, TimeSpan.Zero);
        EnsurePending();

        var now = UtcClock.Now(timeProvider);
        if (NextAttemptAt > now)
        {
            throw new InvalidOperationException($"Delivery {Id} is not due until {NextAttemptAt:O}.");
        }

        Attempts++;
        NextAttemptAt = now + lease;
        LockToken = token;
    }

    public void MarkDelivered(TimeProvider timeProvider)
    {
        EnsureClaimed();
        Status = WebhookDeliveryStatus.Delivered;
        CompletedAt = UtcClock.Now(timeProvider);
        LockToken = null;
    }

    public void RecordFailure(string error, DeliveryRetryPolicy policy, double jitter, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        ArgumentNullException.ThrowIfNull(policy);
        EnsureClaimed();

        var now = UtcClock.Now(timeProvider);
        LastError = error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];
        LockToken = null;

        if (Attempts >= policy.MaxAttempts)
        {
            Status = WebhookDeliveryStatus.DeadLettered;
            CompletedAt = now;
            return;
        }

        NextAttemptAt = now + policy.DelayAfter(Attempts, jitter);
    }

    public void Cancel(TimeProvider timeProvider)
    {
        EnsurePending();
        Status = WebhookDeliveryStatus.Cancelled;
        CompletedAt = UtcClock.Now(timeProvider);
        LockToken = null;
    }

    private void EnsurePending()
    {
        if (Status != WebhookDeliveryStatus.Pending)
        {
            throw new InvalidOperationException($"Delivery {Id} is already {Status}.");
        }
    }

    private void EnsureClaimed()
    {
        EnsurePending();
        if (LockToken is null)
        {
            throw new InvalidOperationException($"Delivery {Id} has to be claimed before an attempt can end.");
        }
    }
}