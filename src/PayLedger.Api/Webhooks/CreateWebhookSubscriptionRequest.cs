using System.ComponentModel.DataAnnotations;

using PayLedger.Core.Webhooks;

namespace PayLedger.Api.Webhooks;

public sealed record CreateWebhookSubscriptionRequest([Required, MaxLength(WebhookSubscription.MaxUrlLength)] string Url);