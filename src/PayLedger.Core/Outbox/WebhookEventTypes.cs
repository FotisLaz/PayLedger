namespace PayLedger.Core.Outbox;

public static class WebhookEventTypes
{
    public const int MaxLength = 64;

    public const string TransferCompleted = "transfer.completed";
    public const string DepositSucceeded = "deposit.succeeded";
    public const string DepositFailed = "deposit.failed";
}