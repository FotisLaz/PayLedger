using System.ComponentModel.DataAnnotations;

namespace FakeProvider;

public sealed class WebhookOptions
{
    public const string SectionName = "Webhook";

    [Required, Url]
    public string Url { get; init; } = string.Empty;

    // The HMAC key is the UTF-8 bytes of this string, the same way the API reads it.
    [Required, MinLength(32)]
    public string Secret { get; init; } = string.Empty;
}