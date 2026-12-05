using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

using PayLedger.Web.Tests.Support;

using WireMock.Server;

namespace PayLedger.Web.Tests.Host;

// The dashboard in-process, with WireMock in place of the PayLedger API. Each test gets its own, so stubs, sessions
// and the circuit breaker never leak between tests.
public sealed class WebFactory : WebApplicationFactory<Program>
{
    public WireMockServer Api { get; } = WireMockServer.Start();

    public TestClock Clock { get; } = new();

    public CapturingLoggerProvider Logs { get; } = new();

    // The cookie is Secure, so the browser stand-in talks https, like a real browser would.
    public HttpClient CreateBrowser() =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Api:BaseUrl", Api.Url);
        builder.UseSetting("Api:Resilience:AttemptTimeout:Timeout", "00:00:01");
        builder.UseSetting("Api:Resilience:TotalRequestTimeout:Timeout", "00:00:03");
        builder.UseSetting("Api:Resilience:Retry:Delay", "00:00:00.010");
        builder.UseSetting("Api:Resilience:CircuitBreaker:MinimumThroughput", "1000");

        // Everything, down to Trace, so a test can check that the token never reaches a log line.
        builder.ConfigureLogging(logging => logging
            .ClearProviders()
            .AddProvider(Logs)
            .AddFilter<CapturingLoggerProvider>(category: null, LogLevel.Trace));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Api.Dispose();
    }
}