using System.Globalization;
using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using PayLedger.Api.Errors;
using PayLedger.Api.Telemetry;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// Azure SQL pauses when it's idle and refuses logins while it resumes. Once the month's free allowance is used up, it
// refuses them until the 1st.
[Collection(ApiCollection.Name)]
public class DatabaseUnavailableTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Login_succeeds_once_a_paused_database_has_resumed()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults, retries: 2);
        var user = await host.CreateUserAsync(UserRole.Customer);
        using var client = host.CreateClient();

        faults.OnConnect(() => faults.Fired == 0 ? SqlFailures.Create(SqlFailures.DatabasePaused) : null);
        var token = await client.GetTokenAsync(user.UserName, user.Password);

        Assert.NotEmpty(token);
        Assert.Equal(1, faults.Fired);
    }

    [Fact]
    public async Task Database_that_stays_paused_gets_a_503_while_liveness_stays_200()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults, retries: 1);
        using var client = host.CreateClient();

        faults.OnConnect(() => SqlFailures.Create(SqlFailures.DatabasePaused));
        var response = await LoginAsync(client);
        var live = await client.GetAsync("/health/live", _ct);

        Assert.Equal(2, faults.Fired);
        await AssertUnavailableAsync(response, "Try again in a moment");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task Used_up_free_allowance_gets_a_503_at_once_that_says_when_the_database_is_back()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults, retries: 3);
        using var client = host.CreateClient();

        faults.OnConnect(() => SqlFailures.Create(SqlFailures.FreeLimitReached));
        var response = await LoginAsync(client);

        Assert.Equal(1, faults.Fired);
        await AssertUnavailableAsync(response, "back on the 1st");
    }

    [Fact]
    public async Task Unreachable_database_gets_a_503_and_readiness_reports_it()
    {
        await using var host = factory.WithWebHostBuilder(b => b.UseUnreachableDatabase());
        using var client = host.CreateClient();

        var response = await LoginAsync(client);
        var ready = await client.GetAsync("/health/ready", _ct);

        await AssertUnavailableAsync(response, "Try again in a moment");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client) =>
        client.PostAsJsonAsync("/api/v1/auth/token", new { userName = "nobody", password = "wrong" }, TestContext.Current.CancellationToken);

    private static async Task AssertUnavailableAsync(HttpResponseMessage response, string detail)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Contains(ProblemTypes.DatabaseUnavailable, body, StringComparison.Ordinal);
        Assert.Contains(detail, body, StringComparison.Ordinal);
        Assert.DoesNotContain("SQL", body, StringComparison.Ordinal);
    }

    // Without the outbox monitor, which connects on its own schedule and would use up the faults.
    private WebApplicationFactory<Program> WithFaults(FaultInjector faults, int retries) =>
        factory.WithWebHostBuilder(b => b
            .UseSetting("Database:MaxRetryCount", retries.ToString(CultureInfo.InvariantCulture))
            .ConfigureTestServices(services =>
            {
                services.Remove(services.Single(s =>
                    s.ServiceType == typeof(IHostedService) && s.ImplementationFactory is Func<IServiceProvider, OutboxPendingMonitor>));
                services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors));
            }));
}