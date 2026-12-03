using PayLedger.Api.Paging;

namespace PayLedger.UnitTests.Paging;

public class UtcTimestampTests
{
    [Theory]
    [InlineData("2026-12-01")]
    [InlineData("2026-12-01T00:00:00")]
    [InlineData("2026-12-01T00:00:00Z")]
    [InlineData("2026-12-01T02:00:00+02:00")]
    public void Timestamp_is_read_as_utc(string value)
    {
        var parsed = UtcTimestampModelBinder.TryParse(value, out var result);

        Assert.True(parsed);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), result);
        Assert.Equal(TimeSpan.Zero, result.Offset);
    }

    [Theory]
    [InlineData("yesterday")]
    [InlineData("2026-13-01")]
    [InlineData("")]
    public void Invalid_timestamp_is_rejected(string value)
    {
        Assert.False(UtcTimestampModelBinder.TryParse(value, out _));
    }
}