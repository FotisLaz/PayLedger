namespace PayLedger.Api.Errors;

// Each type links to its section in docs/problems.md, which says what it means and what a client should do.
public static class ProblemTypes
{
    private const string Base = "https://github.com/FotisLaz/PayLedger/blob/main/docs/problems.md#";

    public const string InsufficientFunds = Base + "insufficient-funds";
    public const string CurrencyMismatch = Base + "currency-mismatch";
    public const string IdempotencyKeyReuse = Base + "idempotency-key-reuse";
    public const string DepositRejected = Base + "deposit-rejected";
    public const string ProviderUnavailable = Base + "provider-unavailable";
    public const string DatabaseUnavailable = Base + "database-unavailable";
}