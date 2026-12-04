using PayLedger.Core.Ledger;

namespace PayLedger.Core.Deposits;

// Written in the same database transaction as the deposit change the event caused, so a redelivered event is a no-op.
public sealed class ProcessedWebhookEvent
{
    public const int MaxEventIdLength = 100;

    private ProcessedWebhookEvent()
    {
        EventId = null!;
    }

    private ProcessedWebhookEvent(string eventId, Guid depositId, DateTimeOffset processedAt)
    {
        EventId = eventId;
        DepositId = depositId;
        ProcessedAt = processedAt;
    }

    public string EventId { get; private set; }

    public Guid DepositId { get; private set; }

    public DateTimeOffset ProcessedAt { get; private set; }

    public static bool IsValidEventId(string? eventId) => eventId is { Length: > 0 and <= MaxEventIdLength } && !string.IsNullOrWhiteSpace(eventId);

    public static ProcessedWebhookEvent Record(string eventId, Guid depositId, TimeProvider timeProvider)
    {
        if (!IsValidEventId(eventId))
        {
            throw new ArgumentException($"An event id is 1 to {MaxEventIdLength} characters.", nameof(eventId));
        }

        if (depositId == Guid.Empty)
        {
            throw new ArgumentException("Deposit id cannot be empty.", nameof(depositId));
        }

        return new ProcessedWebhookEvent(eventId, depositId, UtcClock.Now(timeProvider));
    }
}