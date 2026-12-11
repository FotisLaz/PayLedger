namespace PayLedger.Infrastructure.Reconciliation;

public sealed record ProviderReconciliationReport(
    DateTimeOffset From,
    DateTimeOffset To,
    int DepositsChecked,
    int ChargesChecked,
    int ProviderLookups,
    IReadOnlyList<ProviderReconciliationItem> MissingOnOurSide,
    IReadOnlyList<ProviderReconciliationItem> MissingAtProvider,
    IReadOnlyList<ProviderReconciliationItem> StatusMismatches,
    IReadOnlyList<ProviderReconciliationItem> AmountOrCurrencyMismatches,
    IReadOnlyList<ProviderReconciliationItem> ChargeIdMismatches)
{
    public bool IsConsistent =>
        MissingOnOurSide.Count == 0
        && MissingAtProvider.Count == 0
        && StatusMismatches.Count == 0
        && AmountOrCurrencyMismatches.Count == 0
        && ChargeIdMismatches.Count == 0;
}