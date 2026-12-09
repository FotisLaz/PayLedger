using PayLedger.Core.Idempotency;
using PayLedger.Core.Ledger;

namespace PayLedger.Core.Deposits;

// Money coming in from a card charge at the external provider. A deposit is created Pending, before the provider is
// called, and its id is the provider's idempotency key. Only a Pending deposit can change, and only once.
public sealed class Deposit
{
    public const int MaxChargeIdLength = 100;
    public const int MaxFailureReasonLength = 200;

    // The provider answered our lookup and has no charge for this deposit, which never got a charge id.
    public const string ChargeNotFoundReason = "provider_charge_not_found";

    private Deposit()
    {
        IdempotencyKey = null!;
        Currency = null!;
    }

    private Deposit(Guid id, Guid accountId, Guid requestedBy, string idempotencyKey, Money amount, DateTimeOffset createdAt)
    {
        Id = id;
        AccountId = accountId;
        RequestedBy = requestedBy;
        IdempotencyKey = idempotencyKey;
        Amount = amount.MinorUnits;
        Currency = amount.Currency;
        Status = DepositStatus.Pending;
        CreatedAt = createdAt;
        NextCheckAt = createdAt;
    }

    public Guid Id { get; private set; }

    public Guid AccountId { get; private set; }

    public Guid RequestedBy { get; private set; }

    // The client's Idempotency-Key, so a retried request finds this deposit and sends the provider the same key again.
    public string IdempotencyKey { get; private set; }

    public long Amount { get; private set; }

    public Currency Currency { get; private set; }

    public DepositStatus Status { get; private set; }

    public string? ProviderChargeId { get; private set; }

    public string? FailureReason { get; private set; }

    public Guid? LedgerTransactionId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    // When the recovery worker may next ask the provider about this deposit, if it is still Pending. It starts at
    // CreatedAt; the worker also waits until the deposit is old enough. The worker's claim moves it to the end of its
    // lease and counts RecoveryChecks in SQL.
    public DateTimeOffset NextCheckAt { get; private set; }

    public int RecoveryChecks { get; private set; }

    public Money Money => new(Amount, Currency);

    public static Deposit Request(Account account, Money amount, Guid requestedBy, string idempotencyKey, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount.MinorUnits, nameof(amount));

        if (requestedBy == Guid.Empty)
        {
            throw new ArgumentException("Requester id cannot be empty.", nameof(requestedBy));
        }

        if (!IdempotencyRecord.IsValidKey(idempotencyKey))
        {
            throw new ArgumentException($"An idempotency key is 1 to {IdempotencyRecord.MaxKeyLength} printable ASCII characters.", nameof(idempotencyKey));
        }

        if (amount.Currency != account.Currency)
        {
            throw new CurrencyMismatchException(account.Currency, amount.Currency);
        }

        var now = UtcClock.Now(timeProvider);
        return new Deposit(Guid.CreateVersion7(now), account.Id, requestedBy, idempotencyKey, amount, now);
    }

    public bool Matches(Guid accountId, Money amount) => AccountId == accountId && Money == amount;

    public void AttachCharge(string chargeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chargeId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(chargeId.Length, MaxChargeIdLength, nameof(chargeId));

        if (ProviderChargeId is null)
        {
            ProviderChargeId = chargeId;
        }
        else if (ProviderChargeId != chargeId)
        {
            throw new DepositStateException($"Deposit {Id} already belongs to charge {ProviderChargeId}, not {chargeId}.");
        }
    }

    // Credits the customer and debits the provider settlement account. Balances only change through LedgerTransaction.Post.
    public LedgerTransaction Succeed(Account account, Account settlement, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(settlement);
        EnsurePending();

        if (account.Id != AccountId)
        {
            throw new ArgumentException($"Account {account.Id} is not the account of deposit {Id}.", nameof(account));
        }

        if (settlement.SystemPurpose != SystemPurpose.ProviderSettlement)
        {
            throw new ArgumentException($"Account {settlement.Id} is not a provider settlement account.", nameof(settlement));
        }

        var transaction = LedgerTransaction.Post(
            LedgerTransactionType.Deposit,
            [new Posting(settlement, Money.Negate()), new Posting(account, Money)],
            timeProvider);

        Status = DepositStatus.Succeeded;
        LedgerTransactionId = transaction.Id;
        CompletedAt = transaction.CreatedAt;
        return transaction;
    }

    public void Fail(string reason, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        EnsurePending();

        // The reason comes from the provider, so a long one is cut rather than rejected.
        FailureReason = reason.Length <= MaxFailureReasonLength ? reason : reason[..MaxFailureReasonLength];
        Status = DepositStatus.Failed;
        CompletedAt = UtcClock.Now(timeProvider);
    }

    public void ScheduleRecheck(TimeSpan delay, TimeProvider timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(delay, TimeSpan.Zero);
        EnsurePending();

        NextCheckAt = UtcClock.Now(timeProvider) + delay;
    }

    private void EnsurePending()
    {
        if (Status != DepositStatus.Pending)
        {
            throw new DepositStateException($"Deposit {Id} is already {Status}.");
        }
    }
}