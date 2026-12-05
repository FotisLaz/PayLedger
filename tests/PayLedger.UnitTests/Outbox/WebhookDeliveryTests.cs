using PayLedger.Core.Outbox;
using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Outbox;

public class WebhookDeliveryTests
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);
    private static readonly DeliveryRetryPolicy Policy = new(3, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5));

    private readonly ManualTimeProvider _time = new();

    [Fact]
    public void New_delivery_is_pending_and_due_now_with_no_attempts()
    {
        var delivery = NewDelivery();

        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(0, delivery.Attempts);
        Assert.Equal(FixedTimeProvider.DefaultNow, delivery.NextAttemptAt);
        Assert.Null(delivery.LockToken);
    }

    [Fact]
    public void Claim_counts_the_attempt_and_moves_the_next_attempt_by_the_lease()
    {
        var delivery = NewDelivery();
        var token = Guid.NewGuid();

        delivery.Claim(token, Lease, _time);

        Assert.Equal(1, delivery.Attempts);
        Assert.Equal(FixedTimeProvider.DefaultNow + Lease, delivery.NextAttemptAt);
        Assert.Equal(token, delivery.LockToken);
    }

    [Fact]
    public void Delivery_cannot_be_claimed_before_it_is_due()
    {
        var delivery = NewDelivery();
        delivery.Claim(Guid.NewGuid(), Lease, _time);

        Assert.Throws<InvalidOperationException>(() => delivery.Claim(Guid.NewGuid(), Lease, _time));
    }

    [Fact]
    public void Claim_whose_lease_expired_can_be_taken_over()
    {
        var delivery = NewDelivery();
        delivery.Claim(Guid.NewGuid(), Lease, _time);
        _time.Advance(Lease);
        var takeover = Guid.NewGuid();

        delivery.Claim(takeover, Lease, _time);

        Assert.Equal(2, delivery.Attempts);
        Assert.Equal(takeover, delivery.LockToken);
    }

    [Fact]
    public void Successful_attempt_marks_the_delivery_delivered()
    {
        var delivery = Claimed();

        delivery.MarkDelivered(_time);

        Assert.Equal(WebhookDeliveryStatus.Delivered, delivery.Status);
        Assert.Equal(FixedTimeProvider.DefaultNow, delivery.CompletedAt);
        Assert.Null(delivery.LockToken);
    }

    [Fact]
    public void Failed_attempt_schedules_the_next_one_with_backoff()
    {
        var delivery = Claimed();

        delivery.RecordFailure("HTTP 503", Policy, jitter: 0, _time);

        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(FixedTimeProvider.DefaultNow + Policy.DelayAfter(1, 0), delivery.NextAttemptAt);
        Assert.Equal("HTTP 503", delivery.LastError);
        Assert.Null(delivery.LockToken);
    }

    [Fact]
    public void Delivery_is_dead_lettered_when_the_last_attempt_fails()
    {
        var delivery = NewDelivery();

        for (var attempt = 1; attempt <= Policy.MaxAttempts; attempt++)
        {
            _time.SetTo(delivery.NextAttemptAt);
            delivery.Claim(Guid.NewGuid(), Lease, _time);
            delivery.RecordFailure($"HTTP 500 on attempt {attempt}", Policy, jitter: 0.5, _time);
        }

        Assert.Equal(WebhookDeliveryStatus.DeadLettered, delivery.Status);
        Assert.Equal(Policy.MaxAttempts, delivery.Attempts);
        Assert.Equal(_time.GetUtcNow(), delivery.CompletedAt);
        Assert.Equal("HTTP 500 on attempt 3", delivery.LastError);
    }

    [Fact]
    public void Long_error_is_cut_to_the_limit()
    {
        var delivery = Claimed();

        delivery.RecordFailure(new string('e', WebhookDelivery.MaxErrorLength + 50), Policy, 0, _time);

        Assert.Equal(WebhookDelivery.MaxErrorLength, delivery.LastError!.Length);
    }

    [Fact]
    public void Attempt_cannot_end_before_it_is_claimed()
    {
        var delivery = NewDelivery();

        Assert.Throws<InvalidOperationException>(() => delivery.MarkDelivered(_time));
        Assert.Throws<InvalidOperationException>(() => delivery.RecordFailure("HTTP 500", Policy, 0, _time));
    }

    [Fact]
    public void Finished_delivery_cannot_change()
    {
        var delivered = Claimed();
        delivered.MarkDelivered(_time);
        var cancelled = NewDelivery();
        cancelled.Cancel(_time);

        Assert.Throws<InvalidOperationException>(() => delivered.Claim(Guid.NewGuid(), Lease, _time));
        Assert.Throws<InvalidOperationException>(() => delivered.RecordFailure("HTTP 500", Policy, 0, _time));
        Assert.Throws<InvalidOperationException>(() => delivered.Cancel(_time));
        Assert.Throws<InvalidOperationException>(() => cancelled.Claim(Guid.NewGuid(), Lease, _time));
        Assert.Throws<InvalidOperationException>(() => cancelled.MarkDelivered(_time));
    }

    [Fact]
    public void Dead_lettered_delivery_cannot_be_claimed_again()
    {
        var delivery = NewDelivery();
        var oneAttempt = new DeliveryRetryPolicy(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        delivery.Claim(Guid.NewGuid(), Lease, _time);
        delivery.RecordFailure("timeout", oneAttempt, 0, _time);

        Assert.Equal(WebhookDeliveryStatus.DeadLettered, delivery.Status);
        Assert.Throws<InvalidOperationException>(() => delivery.Claim(Guid.NewGuid(), Lease, _time));
    }

    [Fact]
    public void Delivery_requires_a_message_and_a_subscription()
    {
        Assert.Throws<ArgumentException>(() => WebhookDelivery.Create(Guid.Empty, Guid.NewGuid(), _time));
        Assert.Throws<ArgumentException>(() => WebhookDelivery.Create(Guid.NewGuid(), Guid.Empty, _time));
    }

    private WebhookDelivery NewDelivery() => WebhookDelivery.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), _time);

    private WebhookDelivery Claimed()
    {
        var delivery = NewDelivery();
        delivery.Claim(Guid.NewGuid(), Lease, _time);
        return delivery;
    }
}