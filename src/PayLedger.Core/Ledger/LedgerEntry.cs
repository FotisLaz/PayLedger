namespace PayLedger.Core.Ledger;

public sealed class LedgerEntry
{
    private LedgerEntry()
    {
        Currency = null!;
    }

    internal LedgerEntry(Guid id, Guid transactionId, Guid accountId, Money amount, DateTimeOffset createdAt)
    {
        Id = id;
        TransactionId = transactionId;
        AccountId = accountId;
        Amount = amount.MinorUnits;
        Currency = amount.Currency;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public Guid TransactionId { get; private set; }

    public Guid AccountId { get; private set; }

    public long Amount { get; private set; }

    public Currency Currency { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}