namespace PayLedger.Web.Tests.Support;

// System time plus an adjustable offset, so a test can move the dashboard's clock forward.
public sealed class TestClock : TimeProvider
{
    private TimeSpan _offset;

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _offset;

    public void Advance(TimeSpan by) => _offset += by;
}