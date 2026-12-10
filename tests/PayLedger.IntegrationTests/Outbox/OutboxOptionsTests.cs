using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace PayLedger.IntegrationTests.Outbox;

[Collection(ApiCollection.Name)]
public class OutboxOptionsTests(ApiFactory factory)
{
    [Fact]
    public void Retry_max_delay_below_the_base_delay_stops_startup_with_its_validation_message()
    {
        using var host = factory.WithWebHostBuilder(b => b
            .UseSetting("Outbox:RetryBaseDelay", "00:10:00")
            .UseSetting("Outbox:RetryMaxDelay", "00:05:00"));

        var error = Assert.Throws<OptionsValidationException>(() => host.Services);

        Assert.Contains("Outbox:RetryMaxDelay must be at least the base delay.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MaxAttempts", "0")]
    [InlineData("RetryBaseDelay", "00:00:00")]
    public void Out_of_range_retry_settings_stop_startup_with_their_validation_message(string key, string value)
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting($"Outbox:{key}", value));

        var error = Assert.Throws<OptionsValidationException>(() => host.Services);

        Assert.Contains(nameof(Infrastructure.Outbox.OutboxOptions), error.Message, StringComparison.Ordinal);
        Assert.Contains(key, error.Message, StringComparison.Ordinal);
    }
}