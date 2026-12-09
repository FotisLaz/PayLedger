namespace PayLedger.Api.Deposits;

// What one recovery run did. Pending counts deposits checked again later for any reason other than an outage.
// Errored counts deposits whose answer couldn't be applied; they come back when their lease runs out.
public sealed record RecoveryReport(int Claimed, int Succeeded, int Failed, int Pending, int Unavailable, int AlreadyFinal, int Errored)
{
    public static readonly RecoveryReport Empty = new(0, 0, 0, 0, 0, 0, 0);

    public RecoveryReport Add(RecoveryReport other) => new(
        Claimed + other.Claimed,
        Succeeded + other.Succeeded,
        Failed + other.Failed,
        Pending + other.Pending,
        Unavailable + other.Unavailable,
        AlreadyFinal + other.AlreadyFinal,
        Errored + other.Errored);
}