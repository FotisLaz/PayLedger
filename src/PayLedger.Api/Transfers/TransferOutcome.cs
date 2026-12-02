using PayLedger.Core.Ledger;

namespace PayLedger.Api.Transfers;

public abstract record TransferOutcome
{
    private TransferOutcome()
    {
    }

    public sealed record Succeeded(Guid TransactionId, DateTimeOffset CreatedAt) : TransferOutcome;

    public sealed record DestinationNotFound : TransferOutcome;

    public sealed record InsufficientFunds : TransferOutcome;

    public sealed record CurrencyMismatch(Currency Expected, Currency Actual) : TransferOutcome;
}