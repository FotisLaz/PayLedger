using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// The login rate limit counts per client address. These hosts allow one login per address and hour, so a 429 means two
// requests were counted as the same client.
[Collection(ApiCollection.Name)]
public class ForwardedClientAddressTests(ApiFactory factory)
{
    private const string Ingress = "100.64.0.1";
    private const string WebApp = "100.64.0.9";

    [Fact]
    public async Task Two_dashboard_users_behind_trusted_proxies_get_separate_login_limits()
    {
        await using var host = CalledFrom(Ingress, trusted: "100.64.0.0/10");
        using var client = host.CreateClient();

        var alice = await LoginAsync(client, $"198.51.100.1, {WebApp}");
        var bob = await LoginAsync(client, $"198.51.100.2, {WebApp}");
        var aliceAgain = await LoginAsync(client, $"198.51.100.1, {WebApp}");

        Assert.Equal(HttpStatusCode.Unauthorized, alice);
        Assert.Equal(HttpStatusCode.Unauthorized, bob);
        Assert.Equal(HttpStatusCode.TooManyRequests, aliceAgain);
    }

    // The middleware checks every hop. The ingress alone gets the API only as far as the Web app's address.
    [Fact]
    public async Task Dashboard_users_share_one_limit_when_the_web_apps_address_is_not_trusted()
    {
        await using var host = CalledFrom(Ingress, trusted: $"{Ingress}/32");
        using var client = host.CreateClient();

        var alice = await LoginAsync(client, $"198.51.100.1, {WebApp}");
        var bob = await LoginAsync(client, $"198.51.100.2, {WebApp}");

        Assert.Equal(HttpStatusCode.Unauthorized, alice);
        Assert.Equal(HttpStatusCode.TooManyRequests, bob);
    }

    [Fact]
    public async Task Address_a_caller_wrote_in_front_of_its_own_is_ignored()
    {
        await using var host = CalledFrom(Ingress, trusted: "100.64.0.0/10");
        using var client = host.CreateClient();

        var first = await LoginAsync(client, $"203.0.113.1, 198.51.100.1, {WebApp}");
        var second = await LoginAsync(client, $"203.0.113.2, 198.51.100.1, {WebApp}");

        Assert.Equal(HttpStatusCode.Unauthorized, first);
        Assert.Equal(HttpStatusCode.TooManyRequests, second);
    }

    // The default, with no trusted network, has to behave like the first case and not like "trust everyone".
    [Theory]
    [InlineData(null)]
    [InlineData("10.0.0.0/8")]
    public async Task Address_from_an_untrusted_proxy_is_ignored(string? trusted)
    {
        await using var host = CalledFrom(Ingress, trusted);
        using var client = host.CreateClient();

        var first = await LoginAsync(client, "198.51.100.1");
        var second = await LoginAsync(client, "198.51.100.2");

        Assert.Equal(HttpStatusCode.Unauthorized, first);
        Assert.Equal(HttpStatusCode.TooManyRequests, second);
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/token")
        {
            Content = JsonContent.Create(new { userName = "nobody", password = "wrong-password" }),
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return (await client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
    }

    private WebApplicationFactory<Program> CalledFrom(string address, string? trusted) =>
        factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("RateLimiting:TokenPermitLimit", "1");
            b.UseSetting("RateLimiting:TokenWindow", "01:00:00");
            if (trusted is not null)
            {
                b.UseSetting("ReverseProxy:TrustedNetworks:0", trusted);
            }

            b.ConfigureTestServices(services => services.AddRemoteAddress(address));
        });
}