namespace PayLedger.Core.Outbox;

public enum WebhookDeliveryStatus
{
    Pending = 1,
    Delivered = 2,
    DeadLettered = 3,
    Cancelled = 4,
}