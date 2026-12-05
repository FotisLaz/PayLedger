using System.Net;

using Microsoft.Extensions.Options;

using PayLedger.Core.Webhooks;

namespace PayLedger.Infrastructure.Webhooks;

// Which subscriber URLs PayLedger is willing to call. A subscription URL is chosen by an Admin, but the API then
// sends requests to it from inside our network, so internal targets are refused unless explicitly allowlisted.
// Host names that resolve to internal addresses are caught later, when BlockedAddressConnector connects.
public sealed class SubscriberUrlPolicy(IOptions<WebhookOptions> options)
{
    private static readonly string[] InternalSuffixes = [".localhost", ".local", ".internal"];

    public string? Check(Uri? url) => Check(url, options.Value.InsecureHostAllowlist);

    // Returns null when the URL is allowed, otherwise the reason it isn't.
    public static string? Check(Uri? url, IReadOnlyList<string> insecureHostAllowlist)
    {
        ArgumentNullException.ThrowIfNull(insecureHostAllowlist);

        if (!WebhookSubscription.IsWellFormedUrl(url))
        {
            return $"The URL must be an absolute http or https URL of at most {WebhookSubscription.MaxUrlLength} characters, without credentials or a fragment.";
        }

        var host = url.IdnHost.Trim('[', ']');
        if (IsAllowlisted(host, insecureHostAllowlist))
        {
            return null;
        }

        if (url.Scheme != Uri.UriSchemeHttps)
        {
            return "The URL must use https.";
        }

        if (IPAddress.TryParse(host, out var address))
        {
            return BlockedAddresses.IsBlocked(address) ? "The URL points to a private or internal address." : null;
        }

        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || InternalSuffixes.Any(s => host.EndsWith(s, StringComparison.OrdinalIgnoreCase))
            || !host.Contains('.', StringComparison.Ordinal))
        {
            return "The URL points to an internal host name.";
        }

        return null;
    }

    public bool IsAllowlisted(string host) => IsAllowlisted(host, options.Value.InsecureHostAllowlist);

    private static bool IsAllowlisted(string host, IReadOnlyList<string> allowlist) =>
        allowlist.Any(a => string.Equals(a.Trim('[', ']'), host, StringComparison.OrdinalIgnoreCase));
}