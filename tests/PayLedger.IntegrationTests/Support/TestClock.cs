namespace PayLedger.IntegrationTests.Support;

// System time plus an adjustable offset, so a test can move the API's clock forward and back.
// Timers come from the base class and fire in real time, so Task.Delay(..., clock) never hangs.
public sealed class TestClock : TimeProvider
{
    private TimeSpan _offset;

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _offset;

    public void Advance(TimeSpan by) => _offset += by;

    public void Reset() => _offset = TimeSpan.Zero;
}