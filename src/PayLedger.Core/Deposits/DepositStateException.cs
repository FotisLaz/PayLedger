namespace PayLedger.Core.Deposits;

public sealed class DepositStateException(string message) : InvalidOperationException(message);