using System.Net;
using System.Net.Http.Json;
using System.Text;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Errors;
using PayLedger.Api.Idempotency;
using PayLedger.Api.Transfers;
using PayLedger.Core.Idempotency;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class IdempotencyTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Replaying_a_key_with_the_same_body_returns_the_same_response()
    {
        var (alice, _, source, destination) = await ArrangeAsync();
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        var first = await alice.TransferAsync(body, key);
        var replay = await alice.TransferAsync(body, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(_ct), await replay.Content.ReadAsStringAsync(_ct));
        Assert.False(first.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotencyHeaders.Replayed)));
        Assert.Equal(90_00, await factory.BalanceAsync(source));
    }

    [Fact]
    public async Task Same_body_with_different_formatting_is_a_replay()
    {
        var (alice, _, source, destination) = await ArrangeAsync();
        using var _ = alice;
        var key = TestLedger.NewKey();
        var first = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), key);

        var reordered = $$"""
            {
              "currency" : "EUR",
              "amount" : 1000,
              "destinationAccountId" : "{{destination}}",
              "sourceAccountId" : "{{source}}"
            }
            """;
        using var request = new HttpRequestMessage(HttpMethod.Post, TestLedger.TransfersUrl)
        {
            Content = new StringContent(reordered, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(IdempotencyHeaders.Key, key);
        var replay = await alice.SendAsync(request, _ct);

        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(await first.Content.ReadAsStringAsync(_ct), await replay.Content.ReadAsStringAsync(_ct));
        Assert.Equal(90_00, await factory.BalanceAsync(source));
    }

    [Fact]
    public async Task Reusing_a_key_with_a_different_body_returns_422()
    {
        var (alice, _, source, destination) = await ArrangeAsync();
        using var _ = alice;
        var key = TestLedger.NewKey();
        await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), key);

        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 20_00), key);
        var problem = await response.Content.ReadFromJsonAsync<Problem>(_ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ProblemTypes.IdempotencyKeyReuse, problem!.Type);
        Assert.Equal(90_00, await factory.BalanceAsync(source));
    }

    [Fact]
    public async Task Key_still_in_progress_returns_409()
    {
        var (alice, user, source, destination) = await ArrangeAsync();
        using var _ = alice;
        var key = TestLedger.NewKey();
        await SeedClaimAsync(user.Id, key, source, destination, 10_00);

        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal(100_00, await factory.BalanceAsync(source));
    }

    [Fact]
    public async Task Key_with_an_expired_lease_can_be_retried()
    {
        var (alice, user, source, destination) = await ArrangeAsync();
        using var _ = alice;
        var key = TestLedger.NewKey();
        await SeedClaimAsync(user.Id, key, source, destination, 10_00);

        try
        {
            factory.Clock.Advance(IdempotencyRecord.Lease + TimeSpan.FromSeconds(1));

            var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), key);

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(90_00, await factory.BalanceAsync(source));
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    [Fact]
    public async Task Parallel_requests_with_the_same_key_move_money_once()
    {
        var (alice, _, source, destination) = await ArrangeAsync();
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => alice.TransferAsync(body, key)));
        var created = responses.Where(r => r.StatusCode == HttpStatusCode.Created).ToList();
        var bodies = await Task.WhenAll(created.Select(r => r.Content.ReadAsStringAsync(_ct)));

        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        Assert.NotEmpty(created);
        Assert.Single(bodies.Distinct());
        Assert.Equal(90_00, await factory.BalanceAsync(source));
    }

    [Fact]
    public async Task Same_key_from_two_users_does_not_collide()
    {
        var (alice, _, aliceSource, aliceDestination) = await ArrangeAsync();
        var (bob, _, bobSource, bobDestination) = await ArrangeAsync();
        using var _ = alice;
        using var __ = bob;
        var key = TestLedger.NewKey();

        var aliceResponse = await alice.TransferAsync(TransfersApiTests.Body(aliceSource, aliceDestination, 10_00), key);
        var bobResponse = await bob.TransferAsync(TransfersApiTests.Body(bobSource, bobDestination, 20_00), key);

        Assert.Equal(HttpStatusCode.Created, aliceResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, bobResponse.StatusCode);
        Assert.False(bobResponse.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(90_00, await factory.BalanceAsync(aliceSource));
        Assert.Equal(80_00, await factory.BalanceAsync(bobSource));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("has space")]
    [InlineData("café")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901")]
    public async Task Transfer_without_a_valid_idempotency_key_returns_400(string? key)
    {
        var (alice, _, source, destination) = await ArrangeAsync();
        using var _ = alice;

        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), key);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(100_00, await factory.BalanceAsync(source));
    }

    [Fact]
    public async Task Transfer_from_a_foreign_account_does_not_claim_the_key()
    {
        var (alice, aliceUser) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (_, _, bobSource, bobDestination) = await ArrangeAsync();
        using var _ = alice;
        var key = TestLedger.NewKey();

        var response = await alice.TransferAsync(TransfersApiTests.Body(bobSource, bobDestination, 10_00), key);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(await db.IdempotencyRecords.AnyAsync(r => r.UserId == aliceUser.Id && r.Key == key, _ct));
    }

    // The claim's lease runs out while the request waits for a connection, and a retry with the same key takes the claim
    // over. The first request then finds no claim with its token and moves nothing.
    [Fact]
    public async Task Transfer_whose_claim_is_taken_over_while_it_waits_for_a_connection_moves_money_once()
    {
        var hook = new AfterClaimHook();
        await using var host = WithInterceptor(hook);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);
        HttpResponseMessage? takeover = null;
        hook.Arm(async () =>
        {
            factory.Clock.Advance(IdempotencyRecord.Lease + TimeSpan.FromSeconds(1));
            takeover = await alice.TransferAsync(body, key);
        });

        try
        {
            var first = await alice.TransferAsync(body, key);
            await AssertMovedOnceAsync(host, alice, source, key, body, first, takeover);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    // The same, but the takeover comes after the first request read its claim: its commit fails on the claim token.
    [Fact]
    public async Task Transfer_whose_claim_is_taken_over_after_it_read_the_claim_moves_money_once()
    {
        var hook = new CommandHook();
        await using var host = WithInterceptor(hook);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);
        HttpResponseMessage? takeover = null;
        hook.Arm(
            sql => sql.Contains("FROM [IdempotencyRecords]", StringComparison.Ordinal),
            async () =>
            {
                factory.Clock.Advance(IdempotencyRecord.Lease + TimeSpan.FromSeconds(1));
                takeover = await alice.TransferAsync(body, key);
            });

        try
        {
            var first = await alice.TransferAsync(body, key);
            await AssertMovedOnceAsync(host, alice, source, key, body, first, takeover);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    private async Task AssertMovedOnceAsync(
        WebApplicationFactory<Program> host,
        HttpClient alice,
        Guid source,
        string key,
        object body,
        HttpResponseMessage first,
        HttpResponseMessage? takeover)
    {
        Assert.NotNull(takeover);
        Assert.Equal(HttpStatusCode.Created, takeover.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        Assert.Equal((90_00, 90_00, 2), await host.LedgerOfAsync(source));

        var replay = await alice.TransferAsync(body, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(await takeover.Content.ReadAsStringAsync(_ct), await replay.Content.ReadAsStringAsync(_ct));
    }

    private WebApplicationFactory<Program> WithInterceptor(IInterceptor interceptor) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(interceptor))));

    private static async Task<(HttpClient Client, Guid Source, Guid Destination)> ArrangeAsync(WebApplicationFactory<Program> host)
    {
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var source = await host.CreateFundedAccountAsync(client, 100_00);
        var destination = await client.CreateAccountAsync("Savings");
        return (client, source.Id, destination.Id);
    }

    private async Task<(HttpClient Client, TestUser User, Guid Source, Guid Destination)> ArrangeAsync()
    {
        var (client, user) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var source = await factory.CreateFundedAccountAsync(client, 100_00);
        var destination = await client.CreateAccountAsync("Savings");
        return (client, user, source.Id, destination.Id);
    }

    // Stands in for a request that claimed the key and is still running, or died without finishing.
    private async Task SeedClaimAsync(Guid userId, string key, Guid source, Guid destination, long amount)
    {
        var fingerprint = RequestFingerprint.Compute(
            HttpMethods.Post, TransfersController.Route, new TransferRequest(source, destination, amount, "EUR"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        db.IdempotencyRecords.Add(IdempotencyRecord.Claim(userId, key, fingerprint, factory.Clock));
        await db.SaveChangesAsync(_ct);
    }
}