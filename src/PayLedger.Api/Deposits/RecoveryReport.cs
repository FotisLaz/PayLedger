namespace PayLedger.Api.Deposits;

// What one recovery run did. Pending counts deposits checked again later for any reason other than an outage.
public sealed record RecoveryReport(int Claimed, int Succeeded, int Failed, int Pending, int Unavailable, int AlreadyFinal)
{
    public static readonly RecoveryReport Empty = new(0, 0, 0, 0, 0, 0);

    public RecoveryReport Add(RecoveryReport other) => new(
        Claimed + other.Claimed,
        Succeeded + other.Succeeded,
        Failed + other.Failed,
        Pending + other.Pending,
        Unavailable + other.Unavailable,
        AlreadyFinal + other.AlreadyFinal);
}