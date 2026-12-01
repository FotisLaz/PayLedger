namespace PayLedger.Core.Ledger;

public sealed record Posting(Account Account, Money Amount);