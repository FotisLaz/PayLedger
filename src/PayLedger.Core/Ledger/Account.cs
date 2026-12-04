namespace PayLedger.Core.Ledger;

public sealed class Account
{
    public const int MaxNameLength = 100;

    // System accounts stand in for money outside the ledger, such as cash at the bank or a balance the
    // card provider owes us, so they are allowed to go negative up to this explicit limit.
    public const long SystemOverdraftLimit = 1_000_000_000_00;

    private Account()
    {
        Name = null!;
        Currency = null!;
    }

    private Account(Guid id, Guid? ownerId, string name, Currency currency, long overdraftLimit, DateTimeOffset createdAt)
    {
        Id = id;
        OwnerId = ownerId;
        Name = name;
        Currency = currency;
        OverdraftLimit = overdraftLimit;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    // Null for system accounts such as treasury, which no user owns.
    public Guid? OwnerId { get; private set; }

    public SystemPurpose? SystemPurpose { get; private set; }

    public string Name { get; private set; }

    public Currency Currency { get; private set; }

    // A cache of the sum of this account's ledger entries. Only LedgerTransaction.Post changes it.
    public long Balance { get; private set; }

    public long OverdraftLimit { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static Account Open(string name, Currency currency, TimeProvider timeProvider, long overdraftLimit = 0, Guid? ownerId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, MaxNameLength, nameof(name));
        ArgumentNullException.ThrowIfNull(currency);
        ArgumentOutOfRangeException.ThrowIfNegative(overdraftLimit);

        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("Owner id cannot be empty.", nameof(ownerId));
        }

        var now = UtcClock.Now(timeProvider);
        return new Account(Guid.CreateVersion7(now), ownerId, name.Trim(), currency, overdraftLimit, now);
    }

    public static Account OpenSystem(SystemPurpose purpose, Currency currency, TimeProvider timeProvider)
    {
        var name = purpose switch
        {
            Ledger.SystemPurpose.Treasury => "Treasury",
            Ledger.SystemPurpose.ProviderSettlement => "Provider settlement",
            _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, "Unknown system purpose."),
        };

        ArgumentNullException.ThrowIfNull(currency);
        var account = Open($"{name} {currency}", currency, timeProvider, SystemOverdraftLimit);
        account.SystemPurpose = purpose;
        return account;
    }

    internal bool CanApply(long amount) => checked(Balance + amount) >= -OverdraftLimit;

    internal void Apply(long amount) => Balance = checked(Balance + amount);
}