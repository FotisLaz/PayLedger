namespace PayLedger.Core.Ledger;

public static class Transfer
{
    public static LedgerTransaction Post(Account source, Account destination, Money amount, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount.MinorUnits, nameof(amount));

        return LedgerTransaction.Post(
            LedgerTransactionType.Transfer,
            [new Posting(source, amount.Negate()), new Posting(destination, amount)],
            timeProvider);
    }
}