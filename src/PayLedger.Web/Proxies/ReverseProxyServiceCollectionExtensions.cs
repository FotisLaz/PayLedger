using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

using IPNetwork = System.Net.IPNetwork;

namespace PayLedger.Web.Proxies;

public static class ReverseProxyServiceCollectionExtensions
{
    // Only the ingress is in front of the Web app. Anything left of the address it adds was written by the caller and is
    // never read.
    private const int ForwardLimit = 1;

    public static IServiceCollection AddTrustedProxies(this IServiceCollection services)
    {
        services.AddOptions<ReverseProxyOptions>()
            .BindConfiguration(ReverseProxyOptions.SectionName)
            .Validate(
                o => o.TrustedNetworks.All(n => IPNetwork.TryParse(n, out _)),
                $"{ReverseProxyOptions.SectionName}:{nameof(ReverseProxyOptions.TrustedNetworks)} must be CIDR ranges, such as 10.0.0.0/8.")
            .ValidateOnStart();

        services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<ReverseProxyOptions>>((options, proxy) =>
        {
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var network in proxy.Value.TrustedNetworks)
            {
                options.KnownIPNetworks.Add(IPNetwork.Parse(network));
            }

            // With both lists empty the middleware would believe everyone, so then it must not read any header.
            options.ForwardedHeaders = options.KnownIPNetworks.Count > 0
                ? ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
                : ForwardedHeaders.None;
            options.ForwardLimit = ForwardLimit;
        });

        return services;
    }
}