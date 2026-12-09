namespace PayLedger.Infrastructure.Provider;

public sealed record ChargePage(IReadOnlyList<ProviderCharge> Charges, bool HasMore);