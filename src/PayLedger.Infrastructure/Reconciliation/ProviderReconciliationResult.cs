namespace PayLedger.Infrastructure.Reconciliation;

public abstract record ProviderReconciliationResult
{
    private ProviderReconciliationResult()
    {
    }

    public sealed record Completed(ProviderReconciliationReport Report) : ProviderReconciliationResult;

    // The provider didn't answer, so nothing can be called missing.
    public sealed record ProviderUnavailable : ProviderReconciliationResult;

    // The window holds more than one report may read or look up.
    public sealed record TooLarge(string Reason) : ProviderReconciliationResult;
}