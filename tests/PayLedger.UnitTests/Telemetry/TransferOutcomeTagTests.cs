using PayLedger.Api.Telemetry;
using PayLedger.Api.Transfers;
using PayLedger.Core.Ledger;

namespace PayLedger.UnitTests.Telemetry;

public class TransferOutcomeTagTests
{
    public static TheoryData<TransferOutcome, string> Outcomes => new()
    {
        { new TransferOutcome.Succeeded(Guid.NewGuid(), DateTimeOffset.UnixEpoch), TransferOutcomeTag.Succeeded },
        { new TransferOutcome.InsufficientFunds(), TransferOutcomeTag.InsufficientFunds },
        { new TransferOutcome.CurrencyMismatch(Currency.From("EUR"), Currency.From("USD")), TransferOutcomeTag.CurrencyMismatch },
        { new TransferOutcome.DestinationNotFound(), TransferOutcomeTag.DestinationNotFound },
    };

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void Every_transfer_outcome_maps_to_a_fixed_tag(TransferOutcome outcome, string expected)
    {
        var tag = TransferOutcomeTag.For(outcome);

        Assert.Equal(expected, tag);
        Assert.Contains(tag, TransferOutcomeTag.All);
    }

    [Fact]
    public void Tag_values_are_few_and_distinct()
    {
        Assert.Equal(TransferOutcomeTag.All.Count, TransferOutcomeTag.All.Distinct().Count());
        Assert.All(TransferOutcomeTag.All, t => Assert.Matches("^[a-z_]+$", t));
    }
}