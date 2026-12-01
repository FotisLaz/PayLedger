namespace PayLedger.Core.Ledger;

public sealed class LedgerTransaction
{
    private readonly List<LedgerEntry> _entries = [];

    private LedgerTransaction()
    {
    }

    private LedgerTransaction(Guid id, LedgerTransactionType type, DateTimeOffset createdAt)
    {
        Id = id;
        Type = type;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public LedgerTransactionType Type { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public IReadOnlyList<LedgerEntry> Entries => _entries;

    public static LedgerTransaction Post(LedgerTransactionType type, IReadOnlyList<Posting> postings, TimeProvider timeProvider)
    {
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown transaction type.");
        }

        ArgumentNullException.ThrowIfNull(postings);
        Validate(postings);

        var now = UtcClock.Now(timeProvider);
        var transaction = new LedgerTransaction(Guid.CreateVersion7(now), type, now);

        foreach (var posting in postings)
        {
            posting.Account.Apply(posting.Amount.MinorUnits);
            transaction._entries.Add(new LedgerEntry(
                Guid.CreateVersion7(now), transaction.Id, posting.Account.Id, posting.Amount, now));
        }

        return transaction;
    }

    // Every check runs before any balance changes, so a rejected transaction leaves all accounts untouched.
    private static void Validate(IReadOnlyList<Posting> postings)
    {
        if (postings.Count < 2)
        {
            throw new LedgerException("A ledger transaction needs at least two entries.");
        }

        if (postings.Select(p => p.Account.Id).Distinct().Count() != postings.Count)
        {
            throw new LedgerException("Each account can appear only once in a ledger transaction.");
        }

        var total = Money.Zero(postings[0].Amount.Currency);
        foreach (var posting in postings)
        {
            if (posting.Amount.MinorUnits == 0)
            {
                throw new LedgerException("A ledger entry cannot have a zero amount.");
            }

            if (posting.Amount.Currency != posting.Account.Currency)
            {
                throw new CurrencyMismatchException(posting.Account.Currency, posting.Amount.Currency);
            }

            total = total.Add(posting.Amount);
        }

        if (total.MinorUnits != 0)
        {
            throw new LedgerException($"Ledger entries must sum to zero but sum to {total.MinorUnits}.");
        }

        foreach (var posting in postings)
        {
            if (!posting.Account.CanApply(posting.Amount.MinorUnits))
            {
                throw new InsufficientFundsException(posting.Account.Id);
            }
        }
    }
}