using PayLedger.Core.Outbox;

namespace PayLedger.Infrastructure.Outbox;

// A class rather than a record, so the secret never ends up in a generated ToString.
public sealed class ClaimedDelivery(
    WebhookDelivery delivery, string eventType, string payload, string? traceParent, Uri url, string secret, bool subscriptionActive)
{
    public WebhookDelivery Delivery { get; } = delivery;

    public Guid EventId => Delivery.OutboxMessageId;

    public string EventType { get; } = eventType;

    public string Payload { get; } = payload;

    public string? TraceParent { get; } = traceParent;

    public Uri Url { get; } = url;

    public string Secret { get; } = secret;

    public bool SubscriptionActive { get; } = subscriptionActive;
}