using PayLedger.Core.Ledger;

namespace PayLedger.UnitTests.Ledger;

public class TransferTests
{
    private static readonly Currency Eur = Currency.From("EUR");
    private static readonly Currency Usd = Currency.From("USD");
    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void Transfer_moves_money_and_writes_entries_that_sum_to_zero()
    {
        var alice = Funded(10_000);
        var bob = Account.Open("Bob", Eur, _time);

        var transaction = Transfer.Post(alice, bob, new Money(2_500, Eur), _time);

        Assert.Equal(LedgerTransactionType.Transfer, transaction.Type);
        Assert.Equal(7_500, alice.Balance);
        Assert.Equal(2_500, bob.Balance);
        Assert.Equal(0, transaction.Entries.Sum(e => e.Amount));
        Assert.Contains(transaction.Entries, e => e.AccountId == alice.Id && e.Amount == -2_500);
        Assert.Contains(transaction.Entries, e => e.AccountId == bob.Id && e.Amount == 2_500);
    }

    [Fact]
    public void Transfer_fails_when_balance_is_insufficient()
    {
        var alice = Funded(1_000);
        var bob = Account.Open("Bob", Eur, _time);

        Assert.Throws<InsufficientFundsException>(() => Transfer.Post(alice, bob, new Money(1_001, Eur), _time));
        Assert.Equal(1_000, alice.Balance);
        Assert.Equal(0, bob.Balance);
    }

    [Fact]
    public void Transfer_can_use_the_overdraft_up_to_its_limit()
    {
        var overdrawn = Account.Open("Overdrawn", Eur, _time, overdraftLimit: 500);
        var bob = Account.Open("Bob", Eur, _time);

        Transfer.Post(overdrawn, bob, new Money(500, Eur), _time);

        Assert.Equal(-500, overdrawn.Balance);
        Assert.Throws<InsufficientFundsException>(() => Transfer.Post(overdrawn, bob, new Money(1, Eur), _time));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void Transfer_fails_for_a_zero_or_negative_amount(long amount)
    {
        var alice = Funded(1_000);
        var bob = Account.Open("Bob", Eur, _time);

        Assert.Throws<ArgumentOutOfRangeException>(() => Transfer.Post(alice, bob, new Money(amount, Eur), _time));
        Assert.Equal(1_000, alice.Balance);
    }

    [Fact]
    public void Transfer_fails_to_the_same_account()
    {
        var alice = Funded(1_000);

        Assert.Throws<LedgerException>(() => Transfer.Post(alice, alice, new Money(100, Eur), _time));
        Assert.Equal(1_000, alice.Balance);
    }

    [Fact]
    public void Transfer_fails_between_accounts_in_different_currencies()
    {
        var alice = Funded(1_000);
        var dollars = Account.Open("Dollars", Usd, _time);

        Assert.Throws<CurrencyMismatchException>(() => Transfer.Post(alice, dollars, new Money(100, Eur), _time));
        Assert.Equal(1_000, alice.Balance);
        Assert.Equal(0, dollars.Balance);
    }

    [Fact]
    public void Transfer_fails_when_the_amount_is_not_in_the_account_currency()
    {
        var alice = Funded(1_000);
        var bob = Account.Open("Bob", Eur, _time);

        Assert.Throws<CurrencyMismatchException>(() => Transfer.Post(alice, bob, new Money(100, Usd), _time));
        Assert.Equal(1_000, alice.Balance);
    }

    private Account Funded(long amount)
    {
        var treasury = Account.Open("Treasury", Eur, _time, overdraftLimit: long.MaxValue);
        var account = Account.Open("Alice", Eur, _time);
        LedgerTransaction.Post(
            LedgerTransactionType.OpeningBalance,
            [new Posting(treasury, new Money(-amount, Eur)), new Posting(account, new Money(amount, Eur))],
            _time);
        return account;
    }
}