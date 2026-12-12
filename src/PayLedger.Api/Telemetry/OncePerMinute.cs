namespace PayLedger.Api.Telemetry;

// Keeps a line that is logged on every poll down to one a minute, whatever the polling interval is. For one caller at
// a time, such as a background loop.
public sealed class OncePerMinute(TimeProvider timeProvider)
{
    private DateTimeOffset _next = DateTimeOffset.MinValue;

    public bool TryTake()
    {
        var now = timeProvider.GetUtcNow();
        if (now < _next)
        {
            return false;
        }

        _next = now + TimeSpan.FromMinutes(1);
        return true;
    }
}