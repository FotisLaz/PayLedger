using PayLedger.Core.Outbox;

namespace PayLedger.UnitTests.Outbox;

public class DeliveryRetryPolicyTests
{
    private static readonly DeliveryRetryPolicy Policy = new(10, TimeSpan.FromSeconds(10), TimeSpan.FromHours(1));

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    [InlineData(3, 40)]
    [InlineData(6, 320)]
    public void Delay_doubles_with_each_attempt(int attempt, int fullSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(fullSeconds), Policy.DelayAfter(attempt, jitter: 0.999999999).RoundToSeconds());
    }

    [Theory]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(int.MaxValue)]
    public void Delay_is_capped_at_the_maximum(int attempt)
    {
        Assert.True(Policy.DelayAfter(attempt, jitter: 0.999999999) <= TimeSpan.FromHours(1));
        Assert.Equal(TimeSpan.FromMinutes(30), Policy.DelayAfter(attempt, jitter: 0));
    }

    [Theory]
    [InlineData(0.0, 5_000)]
    [InlineData(0.5, 7_500)]
    public void Jitter_scales_the_delay_between_half_and_all_of_it(double jitter, int expectedMilliseconds)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMilliseconds), Policy.DelayAfter(1, jitter));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.0)]
    [InlineData(double.NaN)]
    public void Jitter_outside_zero_to_one_is_rejected(double jitter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Policy.DelayAfter(1, jitter));
    }

    [Fact]
    public void Attempt_numbers_start_at_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Policy.DelayAfter(0, 0));
    }

    [Fact]
    public void Policy_rejects_a_maximum_below_the_base_delay()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeliveryRetryPolicy(3, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Policy_needs_at_least_one_attempt()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeliveryRetryPolicy(0, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)));
    }
}

internal static class TimeSpanRounding
{
    public static TimeSpan RoundToSeconds(this TimeSpan value) => TimeSpan.FromSeconds(Math.Round(value.TotalSeconds));
}