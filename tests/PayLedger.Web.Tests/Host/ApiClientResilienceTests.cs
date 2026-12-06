using System.Net;
using System.Security.Claims;

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Web.Api;
using PayLedger.Web.Auth;
using PayLedger.Web.Client.Api;
using PayLedger.Web.Tests.Auth;

using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace PayLedger.Web.Tests.Host;

// The real PayLedgerApiClient with its resilience pipeline, as the app registers it.
public class ApiClientResilienceTests
{
    private static readonly TransferRequest Transfer = new(ApiStubs.AliceEur, Guid.NewGuid(), 2500, "EUR");

    [Fact]
    public async Task Transfer_retried_after_a_503_sends_the_same_idempotency_key()
    {
        await using var web = new WebFactory();
        web.Api.Given(Request.Create().WithPath(ApiStubs.TransfersPath)).InScenario("retry").WillSetStateTo("failed once")
            .RespondWith(Response.Create().WithStatusCode(503));
        web.Api.Given(Request.Create().WithPath(ApiStubs.TransfersPath)).InScenario("retry").WhenStateIs("failed once")
            .RespondWith(ApiStubs.Json(201, new { id = Guid.NewGuid(), Transfer.SourceAccountId, Transfer.DestinationAccountId, Transfer.Amount, Transfer.Currency, createdAt = DateTimeOffset.UtcNow }));

        var result = await SendTransferAsync(web, "key-1");

        Assert.Equal(201, result.StatusCode);
        var calls = web.Api.CallsTo(ApiStubs.TransfersPath);
        Assert.Equal(2, calls.Count);
        Assert.All(calls, c => Assert.Equal("key-1", c.RequestMessage!.Headers!["Idempotency-Key"].Single()));
    }

    [Theory]
    [InlineData(409)]
    [InlineData(429)]
    public async Task Transfer_answered_409_or_429_is_not_retried(int status)
    {
        await using var web = new WebFactory();
        web.Api.Answer(
            ApiStubs.TransfersPath,
            ApiStubs.Json(status, new { status, title = "Try again" }).WithHeader("Retry-After", "1"));

        var result = await SendTransferAsync(web, "key-1");

        Assert.Equal(status, result.StatusCode);
        Assert.Single(web.Api.CallsTo(ApiStubs.TransfersPath));
    }

    [Fact]
    public async Task Total_timeout_as_long_as_the_idempotency_lease_stops_startup()
    {
        await using var web = new WebFactory();
        await using var tooSlow = web.WithWebHostBuilder(b => b.UseSetting("Api:Resilience:TotalRequestTimeout:Timeout", "00:00:30"));

        var error = Assert.ThrowsAny<Exception>(() => tooSlow.Services);

        Assert.Contains("shorter than the 30 second idempotency lease", error.ToString());
    }

    private static async Task<ApiResult<Transfer>> SendTransferAsync(WebFactory web, string key)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<SessionStore>();
        await sessions.StoreAsync(SessionStoreTests.Ticket("s1", "token", web.Clock.GetUtcNow().AddHours(1)));

        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(SessionClaims.SessionId, "s1")], "test"));
        var authentication = (IHostEnvironmentAuthenticationStateProvider)scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>();
        authentication.SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));

        var api = scope.ServiceProvider.GetRequiredService<PayLedgerApiClient>();
        return await api.CreateTransferAsync(Transfer, key, TestContext.Current.CancellationToken);
    }
}