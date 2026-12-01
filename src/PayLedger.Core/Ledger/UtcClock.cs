namespace PayLedger.Core.Ledger;

internal static class UtcClock
{
    public static DateTimeOffset Now(TimeProvider timeProvider)
    {
        var now = timeProvider.GetUtcNow();
        if (now.Offset != TimeSpan.Zero)
        {
            throw new InvalidOperationException("The TimeProvider must return UTC times.");
        }

        return now;
    }
}