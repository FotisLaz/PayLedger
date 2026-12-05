using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Outbox;

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = FixedTimeProvider.DefaultNow;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;

    public void SetTo(DateTimeOffset now) => _now = now;
}