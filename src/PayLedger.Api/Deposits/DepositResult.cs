using PayLedger.Core.Idempotency;

namespace PayLedger.Api.Deposits;

public abstract record DepositResult
{
    private DepositResult()
    {
    }

    public sealed record Completed(StoredResponse Response) : DepositResult;

    // The key already belongs to a deposit with a different account, amount or currency.
    public sealed record KeyReused : DepositResult;

    public sealed record ProviderUnavailable : DepositResult;

    public sealed record Busy : DepositResult;
}