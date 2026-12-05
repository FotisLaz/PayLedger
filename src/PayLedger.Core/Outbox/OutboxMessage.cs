using System.Diagnostics;

using PayLedger.Core.Ledger;

namespace PayLedger.Core.Outbox;

// An event written in the same database transaction as the business change it describes. Its id is the event id
// that every subscriber sees on every delivery attempt. The dispatcher later expands it into one WebhookDelivery
// per active subscription and marks it processed.
public sealed class OutboxMessage
{
    // A W3C traceparent: "00-" + 32 hex trace id + "-" + 16 hex span id + "-" + 2 hex flags.
    public const int TraceParentLength = 55;

    private OutboxMessage()
    {
        Type = null!;
        Payload = null!;
    }

    private OutboxMessage(Guid id, string type, string payload, DateTimeOffset createdAt, string? traceParent)
    {
        Id = id;
        Type = type;
        Payload = payload;
        CreatedAt = createdAt;
        NextAttemptAt = createdAt;
        TraceParent = traceParent;
    }

    public Guid Id { get; private set; }

    public string Type { get; private set; }

    // The exact JSON body that is signed and sent.
    public string Payload { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    // When the message is due for expansion. A dispatcher that claims it moves this forward by its lease.
    public DateTimeOffset NextAttemptAt { get; private set; }

    public Guid? LockToken { get; private set; }

    public DateTimeOffset? ProcessedAt { get; private set; }

    // The trace of the request that wrote the event. Deliveries link to it; it never leaves our side.
    public string? TraceParent { get; private set; }

    // The payload is built from the message's own id and time, so the body and the columns always agree. A trace
    // parent that isn't a valid W3C traceparent is dropped: it only serves telemetry and must never fail the write.
    public static OutboxMessage Create(
        string type, Func<Guid, DateTimeOffset, string> payload, TimeProvider timeProvider, string? traceParent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(type.Length, WebhookEventTypes.MaxLength, nameof(type));
        ArgumentNullException.ThrowIfNull(payload);

        var now = UtcClock.Now(timeProvider);
        var id = Guid.CreateVersion7(now);
        var body = payload(id, now);
        ArgumentException.ThrowIfNullOrWhiteSpace(body, nameof(payload));

        return new OutboxMessage(id, type, body, now, IsTraceParent(traceParent) ? traceParent : null);
    }

    public void MarkProcessed(TimeProvider timeProvider)
    {
        if (ProcessedAt is not null)
        {
            throw new InvalidOperationException($"Outbox message {Id} is already processed.");
        }

        ProcessedAt = UtcClock.Now(timeProvider);
        LockToken = null;
    }

    private static bool IsTraceParent(string? value) =>
        value is { Length: TraceParentLength } && ActivityContext.TryParse(value, traceState: null, out _);
}