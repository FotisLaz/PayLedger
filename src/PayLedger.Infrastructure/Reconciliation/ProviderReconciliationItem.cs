namespace PayLedger.Infrastructure.Reconciliation;

// One deposit or charge that doesn't agree with the other side. A side that has nothing leaves its fields null.
public sealed record ProviderReconciliationItem(
    string Reference,
    Guid? DepositId,
    string? OurChargeId,
    string? ProviderChargeId,
    string? OurStatus,
    string? ProviderStatus,
    long? OurAmount,
    long? ProviderAmount,
    string? OurCurrency,
    string? ProviderCurrency);