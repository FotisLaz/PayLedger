using PayLedger.Core.Outbox;
using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Outbox;

// Claiming only happens in OutboxStore's SQL, so the rules for a claimed delivery (delivered, retried, dead-lettered)
// are covered by OutboxDispatcherTests in the integration tests.
public class WebhookDeliveryTests
{
    private static readonly DeliveryRetryPolicy Policy = new(3, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5));

    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void New_delivery_is_pending_and_due_now_with_no_attempts()
    {
        var delivery = NewDelivery();

        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(0, delivery.Attempts);
        Assert.Equal(FixedTimeProvider.DefaultNow, delivery.NextAttemptAt);
        Assert.Equal(FixedTimeProvider.DefaultNow, delivery.CreatedAt);
        Assert.Null(delivery.LockToken);
        Assert.Equal(7, delivery.Id.Version);
    }

    [Fact]
    public void Attempt_cannot_end_before_it_is_claimed()
    {
        var delivery = NewDelivery();

        Assert.Throws<InvalidOperationException>(() => delivery.MarkDelivered(_time));
        Assert.Throws<InvalidOperationException>(() => delivery.RecordFailure("HTTP 500", Policy, 0, _time));
        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
    }

    [Fact]
    public void Pending_delivery_can_be_cancelled()
    {
        var delivery = NewDelivery();

        delivery.Cancel(_time);

        Assert.Equal(WebhookDeliveryStatus.Cancelled, delivery.Status);
        Assert.Equal(FixedTimeProvider.DefaultNow, delivery.CompletedAt);
    }

    [Fact]
    public void Cancelled_delivery_cannot_change()
    {
        var delivery = NewDelivery();
        delivery.Cancel(_time);

        Assert.Throws<InvalidOperationException>(() => delivery.Cancel(_time));
        Assert.Throws<InvalidOperationException>(() => delivery.MarkDelivered(_time));
        Assert.Throws<InvalidOperationException>(() => delivery.RecordFailure("HTTP 500", Policy, 0, _time));
    }

    [Fact]
    public void Delivery_requires_a_message_and_a_subscription()
    {
        Assert.Throws<ArgumentException>(() => WebhookDelivery.Create(Guid.Empty, Guid.NewGuid(), _time));
        Assert.Throws<ArgumentException>(() => WebhookDelivery.Create(Guid.NewGuid(), Guid.Empty, _time));
    }

    private WebhookDelivery NewDelivery() => WebhookDelivery.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), _time);
}