namespace PayLedger.Api.Proxies;

public sealed class ReverseProxyOptions
{
    public const string SectionName = "ReverseProxy";

    // CIDR ranges of the proxies whose X-Forwarded-* headers are believed. Empty means nobody is, which is right
    // everywhere without a proxy in front, such as Compose.
    public string[] TrustedNetworks { get; init; } = [];
}