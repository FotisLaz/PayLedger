namespace PayLedger.Core.Ledger;

public class LedgerException(string message) : Exception(message);

public sealed class CurrencyMismatchException(Currency expected, Currency actual)
    : LedgerException($"Expected currency {expected} but got {actual}.")
{
    public Currency Expected { get; } = expected;

    public Currency Actual { get; } = actual;
}

public sealed class InsufficientFundsException(Guid accountId)
    : LedgerException($"Account {accountId} has insufficient funds.")
{
    public Guid AccountId { get; } = accountId;
}