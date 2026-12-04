namespace PayLedger.Api.Deposits;

public enum WebhookResult
{
    Applied,
    AlreadyProcessed,
    Ignored,
    UnknownDepositReference,
    Busy,
}