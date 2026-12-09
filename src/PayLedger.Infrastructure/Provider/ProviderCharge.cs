namespace PayLedger.Infrastructure.Provider;

public enum ProviderChargeStatus
{
    Pending,
    Succeeded,
    Failed,
}

// What the provider says about one charge, from a webhook event or from a lookup.
public sealed record ProviderCharge(
    string ChargeId, string Reference, long Amount, string Currency, ProviderChargeStatus Status, string? FailureReason);