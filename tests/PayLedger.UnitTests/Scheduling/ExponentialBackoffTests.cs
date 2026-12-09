using PayLedger.Core.Scheduling;
using PayLedger.UnitTests.Outbox;

namespace PayLedger.UnitTests.Scheduling;

public class ExponentialBackoffTests
{
    private static readonly ExponentialBackoff Backoff = new(TimeSpan.FromMinutes(1), TimeSpan.FromHours(1));

    [Theory]
    [InlineData(1, 60)]
    [InlineData(2, 120)]
    [InlineData(4, 480)]
    public void Delay_doubles_with_each_attempt(int attempt, int fullSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(fullSeconds), Backoff.DelayAfter(attempt, jitter: 0.999999999).RoundToSeconds());
    }

    [Fact]
    public void Delay_is_capped_at_the_maximum()
    {
        Assert.Equal(TimeSpan.FromMinutes(30), Backoff.DelayAfter(int.MaxValue, jitter: 0));
    }

    [Fact]
    public void Jitter_outside_zero_to_one_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Backoff.DelayAfter(1, 1.0));
    }

    [Fact]
    public void Maximum_below_the_base_delay_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExponentialBackoff(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1)));
    }
}