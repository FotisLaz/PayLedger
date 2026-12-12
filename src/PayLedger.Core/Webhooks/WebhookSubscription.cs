using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

using PayLedger.Core.Ledger;

namespace PayLedger.Core.Webhooks;

// A URL that receives every outbound event, signed with its own secret. Deactivated rather than deleted, because
// deliveries keep pointing at it.
public sealed class WebhookSubscription
{
    public const int MaxUrlLength = 2048;
    public const int MinSecretLength = 32;
    public const int MaxSecretLength = 100;

    private const int GeneratedSecretBytes = 32;

    private WebhookSubscription()
    {
        Url = null!;
        Secret = null!;
    }

    private WebhookSubscription(Guid id, string url, string secret, DateTimeOffset createdAt)
    {
        Id = id;
        Url = url;
        Secret = secret;
        IsActive = true;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public string Url { get; private set; }

    // The HMAC key for this subscriber's signatures. It is stored as is, because signing needs it.
    public string Secret { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? DeactivatedAt { get; private set; }

    public static string GenerateSecret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(GeneratedSecretBytes));

    // Only the shape of the URL. Which hosts and schemes are allowed is the caller's policy.
    public static bool IsWellFormedUrl([NotNullWhen(true)] Uri? url) =>
        url is { IsAbsoluteUri: true }
        && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
        && url.UserInfo.Length == 0
        && url.Fragment.Length == 0
        && url.AbsoluteUri.Length <= MaxUrlLength;

    public static WebhookSubscription Create(Uri url, string secret, TimeProvider timeProvider)
    {
        if (!IsWellFormedUrl(url))
        {
            throw new ArgumentException(
                $"A subscription URL is an absolute http or https URL of at most {MaxUrlLength} characters, without credentials or a fragment.",
                nameof(url));
        }

        ThrowIfInvalidSecret(secret);
        var now = UtcClock.Now(timeProvider);
        return new WebhookSubscription(Guid.CreateVersion7(now), url.AbsoluteUri, secret, now);
    }

    // Every delivery from now on is signed with the new secret, the ones already waiting included.
    public void ReplaceSecret(string secret)
    {
        ThrowIfInvalidSecret(secret);
        Secret = secret;
    }

    public void Deactivate(TimeProvider timeProvider)
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        DeactivatedAt = UtcClock.Now(timeProvider);
    }

    private static void ThrowIfInvalidSecret(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.Length is < MinSecretLength or > MaxSecretLength || string.IsNullOrWhiteSpace(secret))
        {
            throw new ArgumentException($"A subscription secret is {MinSecretLength} to {MaxSecretLength} characters.", nameof(secret));
        }
    }
}