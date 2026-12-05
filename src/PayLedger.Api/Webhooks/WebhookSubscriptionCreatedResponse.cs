namespace PayLedger.Api.Webhooks;

// The only response that ever contains the secret.
public sealed record WebhookSubscriptionCreatedResponse(Guid Id, string Url, string Secret, DateTimeOffset CreatedAt);