using PayLedger.Core.Ledger;

namespace PayLedger.UnitTests.Ledger;

public class AccountTests
{
    private static readonly Currency Eur = Currency.From("EUR");
    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void New_account_starts_with_zero_balance_and_no_overdraft()
    {
        var account = Account.Open("Savings", Eur, _time);

        Assert.Equal(0, account.Balance);
        Assert.Equal(0, account.OverdraftLimit);
        Assert.Equal(Eur, account.Currency);
        Assert.Equal(FixedTimeProvider.DefaultNow, account.CreatedAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Account_requires_a_name(string name)
    {
        Assert.ThrowsAny<ArgumentException>(() => Account.Open(name, Eur, _time));
    }

    [Fact]
    public void Account_rejects_a_name_longer_than_the_limit()
    {
        var name = new string('a', Account.MaxNameLength + 1);

        Assert.Throws<ArgumentOutOfRangeException>(() => Account.Open(name, Eur, _time));
    }

    [Fact]
    public void Account_rejects_a_negative_overdraft_limit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Account.Open("Savings", Eur, _time, overdraftLimit: -1));
    }

    [Fact]
    public void Account_rejects_a_clock_that_is_not_utc()
    {
        var localTime = new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(2)));

        Assert.Throws<InvalidOperationException>(() => Account.Open("Savings", Eur, localTime));
    }

    [Fact]
    public void Account_without_an_owner_is_not_a_system_account_unless_opened_as_one()
    {
        var account = Account.Open("Treasury", Eur, _time);

        Assert.Null(account.OwnerId);
        Assert.Null(account.SystemPurpose);
    }

    [Theory]
    [InlineData(SystemPurpose.Treasury, "Treasury EUR")]
    [InlineData(SystemPurpose.ProviderSettlement, "Provider settlement EUR")]
    public void System_account_has_no_owner_and_the_system_overdraft_limit(SystemPurpose purpose, string name)
    {
        var account = Account.OpenSystem(purpose, Eur, _time);

        Assert.Null(account.OwnerId);
        Assert.Equal(purpose, account.SystemPurpose);
        Assert.Equal(Account.SystemOverdraftLimit, account.OverdraftLimit);
        Assert.Equal(name, account.Name);
        Assert.Equal(Eur, account.Currency);
    }

    [Fact]
    public void System_account_rejects_an_unknown_purpose()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Account.OpenSystem((SystemPurpose)99, Eur, _time));
    }

    [Fact]
    public void Account_keeps_its_owner()
    {
        var ownerId = Guid.CreateVersion7();

        var account = Account.Open("Savings", Eur, _time, ownerId: ownerId);

        Assert.Equal(ownerId, account.OwnerId);
    }

    [Fact]
    public void Account_rejects_an_empty_owner_id()
    {
        Assert.Throws<ArgumentException>(() => Account.Open("Savings", Eur, _time, ownerId: Guid.Empty));
    }

    [Fact]
    public void Account_id_is_a_version_7_guid_from_the_time_provider()
    {
        var account = Account.Open("Savings", Eur, _time);

        Assert.Equal(7, account.Id.Version);
    }
}