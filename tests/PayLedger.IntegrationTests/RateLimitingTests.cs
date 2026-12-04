using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

using PayLedger.Core.Users;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// Each test gets its own host with low limits. The one-hour window means a window edge can't fall in the middle of a test.
[Collection(ApiCollection.Name)]
public class RateLimitingTests(ApiFactory factory)
{
    private const string TokenUrl = "/api/v1/auth/token";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Transfers_over_the_limit_return_429_with_retry_after()
    {
        await using var limited = WithMoneyMovementLimit(2);
        var (alice, _) = await limited.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await limited.CreateFundedAccountAsync(alice, 100_00);
        var destination = await alice.CreateAccountAsync("Savings");
        var body = TransfersApiTests.Body(source.Id, destination.Id, 1_00);

        var first = await alice.TransferAsync(body, TestLedger.NewKey());
        var second = await alice.TransferAsync(body, TestLedger.NewKey());
        var third = await alice.TransferAsync(body, TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("application/problem+json", third.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(third.Headers.RetryAfter?.Delta);
        Assert.Equal(98_00, await limited.BalanceAsync(source.Id));
    }

    [Fact]
    public async Task Deposits_and_transfers_share_one_limit_per_user()
    {
        await using var limited = WithMoneyMovementLimit(2);
        var (alice, _) = await limited.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await limited.CreateFundedAccountAsync(alice, 100_00);
        var destination = await alice.CreateAccountAsync("Savings");

        var transfer = await alice.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), TestLedger.NewKey());
        var deposit = await alice.DepositAsync(TestDeposits.Body(destination.Id, 1_00), TestLedger.NewKey());
        var overLimit = await alice.DepositAsync(TestDeposits.Body(destination.Id, 1_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Created, transfer.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, deposit.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, overLimit.StatusCode);
        Assert.NotNull(overLimit.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task Transfer_rate_limit_is_per_user()
    {
        await using var limited = WithMoneyMovementLimit(1);
        var (alice, _) = await limited.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await limited.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var __ = bob;
        var body = TransfersApiTests.Body(Guid.NewGuid(), Guid.NewGuid(), 1_00);

        await alice.TransferAsync(body, TestLedger.NewKey());
        var aliceAgain = await alice.TransferAsync(body, TestLedger.NewKey());
        var bobFirst = await bob.TransferAsync(body, TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.TooManyRequests, aliceAgain.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, bobFirst.StatusCode);
    }

    [Fact]
    public async Task Anonymous_transfer_requests_get_401_not_429()
    {
        await using var limited = WithMoneyMovementLimit(1);
        using var client = limited.CreateClient();
        var body = TransfersApiTests.Body(Guid.NewGuid(), Guid.NewGuid(), 1_00);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            statuses.Add((await client.TransferAsync(body, TestLedger.NewKey())).StatusCode);
        }

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.Unauthorized, s));
    }

    [Fact]
    public async Task Token_requests_over_the_limit_return_429()
    {
        await using var limited = factory.WithWebHostBuilder(b => b
            .UseSetting("RateLimiting:TokenPermitLimit", "2")
            .UseSetting("RateLimiting:TokenWindow", "01:00:00"));
        using var client = limited.CreateClient();
        var credentials = new { userName = "nobody", password = "wrong-password" };

        var first = await client.PostAsJsonAsync(TokenUrl, credentials, _ct);
        var second = await client.PostAsJsonAsync(TokenUrl, credentials, _ct);
        var third = await client.PostAsJsonAsync(TokenUrl, credentials, _ct);

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("application/problem+json", third.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(third.Headers.RetryAfter?.Delta);
    }

    private WebApplicationFactory<Program> WithMoneyMovementLimit(int permitLimit) =>
        factory.WithWebHostBuilder(b => b
            .UseSetting("RateLimiting:MoneyMovementPermitLimit", permitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .UseSetting("RateLimiting:MoneyMovementWindow", "01:00:00"));
}