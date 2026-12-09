using PayLedger.Core.Deposits;
using PayLedger.Core.Ledger;
using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Deposits;

public class DepositTests
{
    private const string Key = "deposit-key-1";

    private static readonly Currency Eur = Currency.From("EUR");
    private static readonly Currency Usd = Currency.From("USD");
    private static readonly Guid Requester = Guid.CreateVersion7();

    private readonly FixedTimeProvider _time = new();
    private readonly Account _account;
    private readonly Account _settlement;

    public DepositTests()
    {
        _account = Account.Open("Savings", Eur, _time, ownerId: Requester);
        _settlement = Account.OpenSystem(SystemPurpose.ProviderSettlement, Eur, _time);
    }

    [Fact]
    public void New_deposit_is_pending_with_no_charge_and_no_ledger_transaction()
    {
        var deposit = Request(25_00);

        Assert.Equal(DepositStatus.Pending, deposit.Status);
        Assert.Equal(_account.Id, deposit.AccountId);
        Assert.Equal(Requester, deposit.RequestedBy);
        Assert.Equal(Key, deposit.IdempotencyKey);
        Assert.Equal(new Money(25_00, Eur), deposit.Money);
        Assert.Null(deposit.ProviderChargeId);
        Assert.Null(deposit.LedgerTransactionId);
        Assert.Null(deposit.CompletedAt);
        Assert.Equal(FixedTimeProvider.DefaultNow, deposit.CreatedAt);
        Assert.Equal(7, deposit.Id.Version);
        Assert.Equal(0, _account.Balance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Deposit_fails_for_a_zero_or_negative_amount(long amount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Request(amount));
    }

    [Fact]
    public void Deposit_fails_when_the_amount_is_not_in_the_account_currency()
    {
        var ex = Assert.Throws<CurrencyMismatchException>(
            () => Deposit.Request(_account, new Money(10_00, Usd), Requester, Key, _time));

        Assert.Equal(Eur, ex.Expected);
        Assert.Equal(Usd, ex.Actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    public void Deposit_rejects_an_invalid_idempotency_key(string key)
    {
        Assert.Throws<ArgumentException>(() => Deposit.Request(_account, new Money(10_00, Eur), Requester, key, _time));
    }

    [Fact]
    public void Deposit_rejects_an_empty_requester()
    {
        Assert.Throws<ArgumentException>(() => Deposit.Request(_account, new Money(10_00, Eur), Guid.Empty, Key, _time));
    }

    [Fact]
    public void Successful_deposit_credits_the_account_and_debits_provider_settlement()
    {
        var deposit = Request(25_00);

        var transaction = deposit.Succeed(_account, _settlement, _time);

        Assert.Equal(LedgerTransactionType.Deposit, transaction.Type);
        Assert.Equal(2, transaction.Entries.Count);
        Assert.Equal(0, transaction.Entries.Sum(e => e.Amount));
        Assert.Equal(25_00, transaction.Entries.Single(e => e.AccountId == _account.Id).Amount);
        Assert.Equal(-25_00, transaction.Entries.Single(e => e.AccountId == _settlement.Id).Amount);
        Assert.Equal(25_00, _account.Balance);
        Assert.Equal(-25_00, _settlement.Balance);
        Assert.Equal(DepositStatus.Succeeded, deposit.Status);
        Assert.Equal(transaction.Id, deposit.LedgerTransactionId);
        Assert.Equal(FixedTimeProvider.DefaultNow, deposit.CompletedAt);
    }

    [Fact]
    public void Successful_deposit_requires_a_provider_settlement_account()
    {
        var deposit = Request(25_00);
        var treasury = Account.OpenSystem(SystemPurpose.Treasury, Eur, _time);

        Assert.Throws<ArgumentException>(() => deposit.Succeed(_account, treasury, _time));
        Assert.Equal(DepositStatus.Pending, deposit.Status);
        Assert.Equal(0, _account.Balance);
    }

    [Fact]
    public void Successful_deposit_requires_the_deposit_account()
    {
        var deposit = Request(25_00);
        var other = Account.Open("Other", Eur, _time, ownerId: Requester);

        Assert.Throws<ArgumentException>(() => deposit.Succeed(other, _settlement, _time));
        Assert.Equal(DepositStatus.Pending, deposit.Status);
        Assert.Equal(0, other.Balance);
    }

    [Fact]
    public void Failed_deposit_keeps_the_reason_and_moves_no_money()
    {
        var deposit = Request(25_00);

        deposit.Fail("card_declined", _time);

        Assert.Equal(DepositStatus.Failed, deposit.Status);
        Assert.Equal("card_declined", deposit.FailureReason);
        Assert.Equal(FixedTimeProvider.DefaultNow, deposit.CompletedAt);
        Assert.Null(deposit.LedgerTransactionId);
        Assert.Equal(0, _account.Balance);
    }

    [Fact]
    public void Failure_reason_longer_than_the_limit_is_cut()
    {
        var deposit = Request(25_00);

        deposit.Fail(new string('x', Deposit.MaxFailureReasonLength + 50), _time);

        Assert.Equal(Deposit.MaxFailureReasonLength, deposit.FailureReason!.Length);
    }

    [Fact]
    public void Succeeded_deposit_cannot_change_again()
    {
        var deposit = Request(25_00);
        deposit.Succeed(_account, _settlement, _time);

        Assert.Throws<DepositStateException>(() => deposit.Succeed(_account, _settlement, _time));
        Assert.Throws<DepositStateException>(() => deposit.Fail("card_declined", _time));
        Assert.Equal(DepositStatus.Succeeded, deposit.Status);
        Assert.Equal(25_00, _account.Balance);
    }

    [Fact]
    public void Failed_deposit_cannot_change_again()
    {
        var deposit = Request(25_00);
        deposit.Fail("card_declined", _time);

        Assert.Throws<DepositStateException>(() => deposit.Succeed(_account, _settlement, _time));
        Assert.Throws<DepositStateException>(() => deposit.Fail("other", _time));
        Assert.Equal(DepositStatus.Failed, deposit.Status);
        Assert.Equal(0, _account.Balance);
    }

    [Fact]
    public void Attaching_the_same_charge_twice_is_a_no_op()
    {
        var deposit = Request(25_00);

        deposit.AttachCharge("ch_1");
        deposit.AttachCharge("ch_1");

        Assert.Equal("ch_1", deposit.ProviderChargeId);
    }

    [Fact]
    public void Attaching_a_different_charge_throws()
    {
        var deposit = Request(25_00);
        deposit.AttachCharge("ch_1");

        Assert.Throws<DepositStateException>(() => deposit.AttachCharge("ch_2"));
        Assert.Equal("ch_1", deposit.ProviderChargeId);
    }

    [Fact]
    public void Deposit_matches_only_the_same_account_amount_and_currency()
    {
        var deposit = Request(25_00);

        Assert.True(deposit.Matches(_account.Id, new Money(25_00, Eur)));
        Assert.False(deposit.Matches(_account.Id, new Money(30_00, Eur)));
        Assert.False(deposit.Matches(_account.Id, new Money(25_00, Usd)));
        Assert.False(deposit.Matches(Guid.CreateVersion7(), new Money(25_00, Eur)));
    }

    [Fact]
    public void New_deposit_can_be_checked_by_recovery_from_its_creation()
    {
        var deposit = Request(25_00);

        Assert.Equal(deposit.CreatedAt, deposit.NextCheckAt);
        Assert.Equal(0, deposit.RecoveryChecks);
    }

    [Fact]
    public void Recheck_moves_the_next_check_forward_from_now()
    {
        var deposit = Request(25_00);

        deposit.ScheduleRecheck(TimeSpan.FromMinutes(2), _time);

        Assert.Equal(FixedTimeProvider.DefaultNow.AddMinutes(2), deposit.NextCheckAt);
    }

    [Fact]
    public void Finished_deposit_cannot_be_rechecked()
    {
        var deposit = Request(25_00);
        deposit.Fail(Deposit.ChargeNotFoundReason, _time);

        Assert.Throws<DepositStateException>(() => deposit.ScheduleRecheck(TimeSpan.FromMinutes(1), _time));
    }

    [Fact]
    public void Recheck_needs_a_positive_delay()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Request(25_00).ScheduleRecheck(TimeSpan.Zero, _time));
    }

    private Deposit Request(long amount) => Deposit.Request(_account, new Money(amount, Eur), Requester, Key, _time);
}