namespace PayLedger.Infrastructure.Webhooks;

public sealed record DeliveryResult(bool Delivered, string? Error)
{
    public static readonly DeliveryResult Success = new(true, null);

    public static DeliveryResult Failure(string error) => new(false, error);
}