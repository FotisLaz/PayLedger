using Microsoft.Extensions.Options;

using PayLedger.Core.Webhooks;

namespace PayLedger.Infrastructure.Webhooks;

internal sealed class WebhookOptionsValidator : IValidateOptions<WebhookOptions>
{
    public ValidateOptionsResult Validate(string? name, WebhookOptions options)
    {
        var demo = options.DemoSubscriber;
        if (demo.Url is null)
        {
            return ValidateOptionsResult.Success;
        }

        var key = $"{WebhookOptions.SectionName}:{nameof(WebhookOptions.DemoSubscriber)}";
        if (SubscriberUrlPolicy.Check(demo.Url, options.InsecureHostAllowlist) is { } reason)
        {
            return ValidateOptionsResult.Fail($"{key}:{nameof(DemoSubscriberOptions.Url)} is not allowed. {reason}");
        }

        return demo.Secret is { Length: >= WebhookSubscription.MinSecretLength and <= WebhookSubscription.MaxSecretLength }
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"{key}:{nameof(DemoSubscriberOptions.Secret)} must be {WebhookSubscription.MinSecretLength} to {WebhookSubscription.MaxSecretLength} characters.");
    }
}