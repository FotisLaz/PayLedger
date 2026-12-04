namespace PayLedger.Core.Ledger;

// Marks an account that no user owns. There is at most one account per purpose and currency.
public enum SystemPurpose
{
    Treasury = 1,
    ProviderSettlement = 2,
}