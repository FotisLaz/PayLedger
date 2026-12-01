namespace PayLedger.Core.Ledger;

public sealed class Account
{
    public const int MaxNameLength = 100;

    private Account()
    {
        Name = null!;
        Currency = null!;
    }

    private Account(Guid id, string name, Currency currency, long overdraftLimit, DateTimeOffset createdAt)
    {
        Id = id;
        Name = name;
        Currency = currency;
        OverdraftLimit = overdraftLimit;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; }

    public Currency Currency { get; private set; }

    // A cache of the sum of this account's ledger entries. Only LedgerTransaction.Post changes it.
    public long Balance { get; private set; }

    public long OverdraftLimit { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static Account Open(string name, Currency currency, TimeProvider timeProvider, long overdraftLimit = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, MaxNameLength, nameof(name));
        ArgumentNullException.ThrowIfNull(currency);
        ArgumentOutOfRangeException.ThrowIfNegative(overdraftLimit);

        var now = UtcClock.Now(timeProvider);
        return new Account(Guid.CreateVersion7(now), name.Trim(), currency, overdraftLimit, now);
    }

    internal bool CanApply(long amount) => checked(Balance + amount) >= -OverdraftLimit;

    internal void Apply(long amount) => Balance = checked(Balance + amount);
}