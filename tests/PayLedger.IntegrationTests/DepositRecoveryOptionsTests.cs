using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace PayLedger.IntegrationTests;

// ApiFactory's provider gives up after 5 seconds in total, which these settings are checked against.
[Collection(ApiCollection.Name)]
public class DepositRecoveryOptionsTests(ApiFactory factory)
{
    [Theory]
    // A request may still be waiting on the provider when the grace period ends.
    [InlineData("NotFoundGrace", "00:05:04", "MinAge", "00:05:00")]
    // 20 deposits one lookup at a time can take 20 x 5 seconds, twice that is longer than the lease.
    [InlineData("LookupConcurrency", "1", "ClaimLease", "00:03:00")]
    [InlineData("RecheckBaseDelay", "00:10:00", "RecheckMaxDelay", "00:05:00")]
    [InlineData("LookupConcurrency", "0", "BatchSize", "20")]
    public void Recovery_settings_that_break_a_rule_stop_startup(string key, string value, string otherKey, string otherValue)
    {
        using var host = factory.WithWebHostBuilder(b => b
            .UseSetting($"DepositRecovery:{key}", value)
            .UseSetting($"DepositRecovery:{otherKey}", otherValue));

        var error = Assert.Throws<OptionsValidationException>(() => host.Services);

        Assert.Contains("DepositRecovery", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Minimum_age_within_the_idempotency_lease_stops_startup()
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("DepositRecovery:MinAge", "00:00:30"));

        Assert.Throws<OptionsValidationException>(() => host.Services);
    }
}