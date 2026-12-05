using PayLedger.Core.Outbox;
using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Outbox;

public class OutboxMessageTests
{
    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void New_message_is_due_now_and_not_processed()
    {
        var message = OutboxMessage.Create(WebhookEventTypes.TransferCompleted, (_, _) => "{}", _time);

        Assert.Equal(WebhookEventTypes.TransferCompleted, message.Type);
        Assert.Equal(FixedTimeProvider.DefaultNow, message.CreatedAt);
        Assert.Equal(FixedTimeProvider.DefaultNow, message.NextAttemptAt);
        Assert.Null(message.ProcessedAt);
        Assert.Null(message.LockToken);
    }

    [Fact]
    public void Payload_is_built_from_the_message_id_and_time()
    {
        var message = OutboxMessage.Create(WebhookEventTypes.DepositFailed, (id, at) => $"{id}|{at:O}", _time);

        Assert.Equal($"{message.Id}|{message.CreatedAt:O}", message.Payload);
        Assert.Equal(7, message.Id.Version);
    }

    [Fact]
    public void Message_keeps_a_valid_trace_parent()
    {
        const string traceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

        var message = OutboxMessage.Create(WebhookEventTypes.TransferCompleted, (_, _) => "{}", _time, traceParent);

        Assert.Equal(traceParent, message.TraceParent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-trace-parent")]
    [InlineData("00-00000000000000000000000000000000-b7ad6b7169203331-01")]
    [InlineData("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01-extra")]
    [InlineData("|0af7651916cd43dd8448eb211c80319c.b7ad6b7169203331.")]
    public void Message_drops_a_missing_or_invalid_trace_parent(string? traceParent)
    {
        var message = OutboxMessage.Create(WebhookEventTypes.TransferCompleted, (_, _) => "{}", _time, traceParent);

        Assert.Null(message.TraceParent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Message_requires_a_type(string type)
    {
        Assert.Throws<ArgumentException>(() => OutboxMessage.Create(type, (_, _) => "{}", _time));
    }

    [Fact]
    public void Message_rejects_a_type_longer_than_the_limit()
    {
        var type = new string('t', WebhookEventTypes.MaxLength + 1);

        Assert.Throws<ArgumentOutOfRangeException>(() => OutboxMessage.Create(type, (_, _) => "{}", _time));
    }

    [Fact]
    public void Message_requires_a_payload()
    {
        Assert.Throws<ArgumentException>(() => OutboxMessage.Create(WebhookEventTypes.TransferCompleted, (_, _) => " ", _time));
    }

    [Fact]
    public void Message_rejects_a_clock_that_is_not_utc()
    {
        var local = new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(2)));

        Assert.Throws<InvalidOperationException>(() => OutboxMessage.Create(WebhookEventTypes.TransferCompleted, (_, _) => "{}", local));
    }

    [Fact]
    public void Message_can_be_processed_only_once()
    {
        var message = OutboxMessage.Create(WebhookEventTypes.TransferCompleted, (_, _) => "{}", _time);

        message.MarkProcessed(_time);

        Assert.Equal(FixedTimeProvider.DefaultNow, message.ProcessedAt);
        Assert.Throws<InvalidOperationException>(() => message.MarkProcessed(_time));
    }
}