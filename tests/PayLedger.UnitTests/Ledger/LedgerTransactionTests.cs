using PayLedger.Core.Ledger;

namespace PayLedger.UnitTests.Ledger;

public class LedgerTransactionTests
{
    private static readonly Currency Eur = Currency.From("EUR");
    private static readonly Currency Usd = Currency.From("USD");
    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void Posting_updates_balances_and_creates_entries_that_sum_to_zero()
    {
        var (treasury, alice) = FundedPair(10_000);
        var bob = Open("Bob");

        var transaction = Post(LedgerTransactionType.Transfer, (alice, -2_500), (bob, 2_500));

        Assert.Equal(7_500, alice.Balance);
        Assert.Equal(2_500, bob.Balance);
        Assert.Equal(-10_000, treasury.Balance);
        Assert.Equal(2, transaction.Entries.Count);
        Assert.Equal(0, transaction.Entries.Sum(e => e.Amount));
        Assert.All(transaction.Entries, e => Assert.Equal(transaction.Id, e.TransactionId));
        Assert.All(transaction.Entries, e => Assert.Equal(Eur, e.Currency));
    }

    [Fact]
    public void Posting_takes_ids_and_time_from_the_time_provider()
    {
        var (_, alice) = FundedPair(1_000);
        var bob = Open("Bob");

        var transaction = Post(LedgerTransactionType.Transfer, (alice, -100), (bob, 100));

        Assert.Equal(FixedTimeProvider.DefaultNow, transaction.CreatedAt);
        Assert.All(transaction.Entries, e => Assert.Equal(FixedTimeProvider.DefaultNow, e.CreatedAt));
        Assert.Equal(7, transaction.Id.Version);
    }

    [Fact]
    public void Posting_supports_more_than_two_entries()
    {
        var (_, alice) = FundedPair(1_000);
        var bob = Open("Bob");
        var carol = Open("Carol");

        var transaction = Post(LedgerTransactionType.Transfer, (alice, -300), (bob, 200), (carol, 100));

        Assert.Equal(3, transaction.Entries.Count);
        Assert.Equal(700, alice.Balance);
    }

    [Fact]
    public void Transaction_fails_with_fewer_than_two_entries()
    {
        var alice = Open("Alice");

        Assert.Throws<LedgerException>(() => Post(LedgerTransactionType.Transfer, (alice, 100)));
    }

    [Fact]
    public void Transaction_fails_when_the_same_account_appears_twice()
    {
        var (_, alice) = FundedPair(1_000);

        Assert.Throws<LedgerException>(() => Post(LedgerTransactionType.Transfer, (alice, -100), (alice, 100)));
    }

    [Fact]
    public void Transaction_fails_when_an_entry_is_zero()
    {
        var alice = Open("Alice");
        var bob = Open("Bob");
        var carol = Open("Carol");

        Assert.Throws<LedgerException>(() => Post(LedgerTransactionType.Transfer, (alice, 0), (bob, 0), (carol, 0)));
    }

    [Fact]
    public void Transaction_fails_when_entries_do_not_sum_to_zero()
    {
        var (_, alice) = FundedPair(1_000);
        var bob = Open("Bob");

        Assert.Throws<LedgerException>(() => Post(LedgerTransactionType.Transfer, (alice, -100), (bob, 99)));
        Assert.Equal(1_000, alice.Balance);
        Assert.Equal(0, bob.Balance);
    }

    [Fact]
    public void Transaction_fails_when_an_amount_is_not_in_the_account_currency()
    {
        var (_, alice) = FundedPair(1_000);
        var bob = Open("Bob");

        var postings = new[]
        {
            new Posting(alice, new Money(-100, Eur)),
            new Posting(bob, new Money(100, Usd)),
        };

        Assert.Throws<CurrencyMismatchException>(() => LedgerTransaction.Post(LedgerTransactionType.Transfer, postings, _time));
    }

    [Fact]
    public void Transaction_fails_between_accounts_in_different_currencies()
    {
        var (_, alice) = FundedPair(1_000);
        var dollars = Account.Open("Dollars", Usd, _time);

        var postings = new[]
        {
            new Posting(alice, new Money(-100, Eur)),
            new Posting(dollars, new Money(100, Usd)),
        };

        Assert.Throws<CurrencyMismatchException>(() => LedgerTransaction.Post(LedgerTransactionType.Transfer, postings, _time));
        Assert.Equal(1_000, alice.Balance);
        Assert.Equal(0, dollars.Balance);
    }

    [Fact]
    public void Transfer_fails_when_balance_is_insufficient_and_leaves_balances_unchanged()
    {
        var (_, alice) = FundedPair(1_000);
        var bob = Open("Bob");

        var error = Assert.Throws<InsufficientFundsException>(
            () => Post(LedgerTransactionType.Transfer, (bob, 1_001), (alice, -1_001)));

        Assert.Equal(alice.Id, error.AccountId);
        Assert.Equal(1_000, alice.Balance);
        Assert.Equal(0, bob.Balance);
    }

    [Fact]
    public void Transfer_can_spend_the_whole_balance()
    {
        var (_, alice) = FundedPair(1_000);
        var bob = Open("Bob");

        Post(LedgerTransactionType.Transfer, (alice, -1_000), (bob, 1_000));

        Assert.Equal(0, alice.Balance);
    }

    [Fact]
    public void Overdraft_allows_a_negative_balance_down_to_the_limit()
    {
        var overdrawn = Account.Open("Overdrawn", Eur, _time, overdraftLimit: 500);
        var bob = Open("Bob");

        Post(LedgerTransactionType.Transfer, (overdrawn, -500), (bob, 500));

        Assert.Equal(-500, overdrawn.Balance);
    }

    [Fact]
    public void Overdraft_does_not_allow_going_past_the_limit()
    {
        var overdrawn = Account.Open("Overdrawn", Eur, _time, overdraftLimit: 500);
        var bob = Open("Bob");

        Assert.Throws<InsufficientFundsException>(() => Post(LedgerTransactionType.Transfer, (overdrawn, -501), (bob, 501)));
        Assert.Equal(0, overdrawn.Balance);
    }

    [Fact]
    public void Transaction_fails_for_an_unknown_type()
    {
        var (_, alice) = FundedPair(1_000);
        var bob = Open("Bob");

        Assert.Throws<ArgumentOutOfRangeException>(() => Post((LedgerTransactionType)99, (alice, -100), (bob, 100)));
    }

    [Fact]
    public void Balance_overflow_is_rejected_before_any_balance_changes()
    {
        var treasury = Account.Open("Treasury", Eur, _time, overdraftLimit: long.MaxValue);
        var alice = Open("Alice");
        Post(LedgerTransactionType.OpeningBalance, (treasury, -long.MaxValue), (alice, long.MaxValue));
        var other = Account.Open("Other treasury", Eur, _time, overdraftLimit: long.MaxValue);

        Assert.Throws<OverflowException>(() => Post(LedgerTransactionType.OpeningBalance, (other, -1), (alice, 1)));
        Assert.Equal(long.MaxValue, alice.Balance);
        Assert.Equal(0, other.Balance);
    }

    private Account Open(string name) => Account.Open(name, Eur, _time);

    private (Account Treasury, Account Funded) FundedPair(long amount)
    {
        var treasury = Account.Open("Treasury", Eur, _time, overdraftLimit: long.MaxValue);
        var funded = Open("Alice");
        Post(LedgerTransactionType.OpeningBalance, (treasury, -amount), (funded, amount));
        return (treasury, funded);
    }

    private LedgerTransaction Post(LedgerTransactionType type, params (Account Account, long Amount)[] legs) =>
        LedgerTransaction.Post(type, [.. legs.Select(l => new Posting(l.Account, new Money(l.Amount, l.Account.Currency)))], _time);
}