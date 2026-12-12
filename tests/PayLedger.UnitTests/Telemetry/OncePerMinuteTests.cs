using PayLedger.Api.Telemetry;
using PayLedger.UnitTests.Outbox;

namespace PayLedger.UnitTests.Telemetry;

public class OncePerMinuteTests
{
    [Fact]
    public void Many_polls_in_a_minute_write_one_line()
    {
        var time = new ManualTimeProvider();
        var line = new OncePerMinute(time);
        var written = 0;

        // One poll a second for two minutes.
        for (var second = 0; second < 120; second++)
        {
            written += line.TryTake() ? 1 : 0;
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(2, written);
    }
}