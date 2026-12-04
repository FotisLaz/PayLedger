using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Deposits;

namespace PayLedger.Api.Deposits;

// What gets stored under the Idempotency-Key.
public abstract record DepositOutcome
{
    private DepositOutcome()
    {
    }

    public sealed record Accepted(DepositDto Deposit) : DepositOutcome;

    public sealed record Rejected(DepositDto Deposit) : DepositOutcome;

    public sealed record CurrencyMismatch(Currency Expected, Currency Actual) : DepositOutcome;
}