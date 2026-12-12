using System.Net;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace PayLedger.Web.Tests.Host;

// In Azure the ingress ends TLS and calls the Web app over http, and tells it the browser's address and scheme in
// headers. Only a trusted proxy is believed.
public class ReverseProxyTests
{
    private const string Ingress = "100.64.0.1";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("198.51.100.1", "198.51.100.1")]
    [InlineData("203.0.113.1, 198.51.100.1", "198.51.100.1")]
    public async Task Login_tells_the_api_the_address_the_trusted_ingress_saw(string forwardedFor, string expected)
    {
        await using var web = new WebFactory();
        await using var host = BehindIngress(web, trusted: "100.64.0.0/10");

        Assert.Equal(expected, await LogInFromAsync(web, host, forwardedFor));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("10.0.0.0/8")]
    public async Task Login_ignores_the_address_an_untrusted_caller_claims(string? trusted)
    {
        await using var web = new WebFactory();
        await using var host = BehindIngress(web, trusted);

        Assert.Equal(Ingress, await LogInFromAsync(web, host, "198.51.100.1"));
    }

    // HSTS is only sent on https, so it shows which scheme the app believes it was called with.
    [Theory]
    [InlineData("100.64.0.0/10", true)]
    [InlineData("10.0.0.0/8", false)]
    public async Task Https_at_the_ingress_counts_as_https_only_when_the_ingress_is_trusted(string trusted, bool https)
    {
        await using var web = new WebFactory();
        await using var host = BehindIngress(web, trusted);
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://dashboard.example") });
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.1");
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

        var response = await client.GetAsync("/login", _ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(https, response.Headers.Contains("Strict-Transport-Security"));
    }

    private static async Task<string?> LogInFromAsync(WebFactory web, WebApplicationFactory<Program> host, string forwardedFor)
    {
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        using var browser = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        browser.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);

        await browser.LogInAsync();

        return Assert.Single(web.Api.CallsTo(ApiStubs.TokenPath)).RequestMessage!.Headers!["X-Forwarded-For"].Single();
    }

    private static WebApplicationFactory<Program> BehindIngress(WebFactory web, string? trusted) =>
        web.WithWebHostBuilder(b =>
        {
            if (trusted is not null)
            {
                b.UseSetting("ReverseProxy:TrustedNetworks:0", trusted);
            }

            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter>(new CalledByIngress()));
        });

    // The in-process test server has no connection and so no remote address.
    private sealed class CalledByIngress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(Ingress);
                return following(context);
            });
            next(app);
        };
    }
}