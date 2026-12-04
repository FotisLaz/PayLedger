using PayLedger.Core.Deposits;
using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Deposits;

public class ProcessedWebhookEventTests
{
    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void Processed_event_keeps_its_id_deposit_and_time()
    {
        var depositId = Guid.CreateVersion7();

        var processed = ProcessedWebhookEvent.Record("evt_1", depositId, _time);

        Assert.Equal("evt_1", processed.EventId);
        Assert.Equal(depositId, processed.DepositId);
        Assert.Equal(FixedTimeProvider.DefaultNow, processed.ProcessedAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Processed_event_requires_an_event_id(string eventId)
    {
        Assert.Throws<ArgumentException>(() => ProcessedWebhookEvent.Record(eventId, Guid.CreateVersion7(), _time));
    }

    [Fact]
    public void Processed_event_rejects_an_event_id_longer_than_the_limit()
    {
        var eventId = new string('e', ProcessedWebhookEvent.MaxEventIdLength + 1);

        Assert.Throws<ArgumentException>(() => ProcessedWebhookEvent.Record(eventId, Guid.CreateVersion7(), _time));
    }

    [Fact]
    public void Processed_event_requires_a_deposit()
    {
        Assert.Throws<ArgumentException>(() => ProcessedWebhookEvent.Record("evt_1", Guid.Empty, _time));
    }
}