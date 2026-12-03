namespace PayLedger.Infrastructure.Reconciliation;

public sealed record AccountMismatch(Guid AccountId, string Currency, long Balance, long EntriesTotal)
{
    public long Difference => Balance - EntriesTotal;
}