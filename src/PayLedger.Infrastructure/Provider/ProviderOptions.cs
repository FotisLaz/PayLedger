using System.ComponentModel.DataAnnotations;

namespace PayLedger.Infrastructure.Provider;

public sealed class ProviderOptions
{
    public const string SectionName = "Provider";
    public const string ResilienceSectionName = "Provider:Resilience";
    public const int MinWebhookSecretLength = 32;

    [Required]
    public Uri? BaseUrl { get; init; }

    // Shared with the provider. The HMAC key is the UTF-8 bytes of this string.
    [Required, MinLength(MinWebhookSecretLength)]
    public string WebhookSecret { get; init; } = string.Empty;

    [Range(typeof(TimeSpan), "00:00:30", "01:00:00")]
    public TimeSpan WebhookTolerance { get; init; } = TimeSpan.FromMinutes(5);
}