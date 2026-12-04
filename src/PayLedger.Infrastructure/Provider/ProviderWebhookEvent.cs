namespace PayLedger.Infrastructure.Provider;

public sealed record ProviderWebhookEvent(
    string? Id,
    string? Type,
    string? ChargeId,
    string? Reference,
    long Amount,
    string? Currency,
    string? FailureReason,
    DateTimeOffset CreatedAt)
{
    public const string ChargeSucceeded = "charge.succeeded";
    public const string ChargeFailed = "charge.failed";
}