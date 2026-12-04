using PayLedger.Core.Deposits;

namespace PayLedger.Infrastructure.Deposits;

public sealed record DepositDto(
    Guid Id,
    Guid AccountId,
    long Amount,
    string Currency,
    DepositStatus Status,
    string? FailureReason,
    Guid? TransactionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt)
{
    public static DepositDto From(Deposit deposit)
    {
        ArgumentNullException.ThrowIfNull(deposit);
        return new DepositDto(
            deposit.Id,
            deposit.AccountId,
            deposit.Amount,
            deposit.Currency.Code,
            deposit.Status,
            deposit.FailureReason,
            deposit.LedgerTransactionId,
            deposit.CreatedAt,
            deposit.CompletedAt);
    }
}