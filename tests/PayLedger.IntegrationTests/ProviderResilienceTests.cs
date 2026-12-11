using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.Mvc.Testing;

using PayLedger.Api.Errors;
using PayLedger.Api.Idempotency;
using PayLedger.Core.Deposits;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Deposits;
using PayLedger.IntegrationTests.Support;

using WireMock.Server;

namespace PayLedger.IntegrationTests;

// Each test gets its own provider stub and host, so a failing provider or an open circuit can't leak into other tests.
// With MaxRetryAttempts = 2 from ApiFactory, one deposit request makes at most 3 attempts.
[Collection(ApiCollection.Name)]
public class ProviderResilienceTests(ApiFactory factory)
{
    private const int AttemptsPerRequest = 3;

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Provider_503_is_retried_with_the_same_key_and_the_deposit_is_accepted()
    {
        using var provider = TestProvider.Start();
        TestProvider.FailFirstChargeThenAccept(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;

        var response = await alice.DepositAsync(TestDeposits.Body(account, 10_00), TestLedger.NewKey());
        var deposit = await response.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(DepositStatus.Pending, deposit.Status);
        var requests = provider.ChargeRequests();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal(deposit.Id.ToString(), r.IdempotencyKey));
        Assert.Equal($"ch_{deposit.Id}", (await host.FindDepositAsync(deposit.Id))!.ProviderChargeId);
    }

    [Fact]
    public async Task Provider_that_keeps_answering_429_gives_503_and_the_deposit_stays_pending()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 429);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();

        var response = await alice.DepositAsync(TestDeposits.Body(account, 10_00), key);

        await AssertProviderUnavailableAsync(response);
        Assert.Equal(AttemptsPerRequest, provider.ChargeRequests().Count);
        AssertPendingWithoutCharge(Assert.Single(await host.DepositsForKeyAsync(user.Id, key)));
    }

    [Fact]
    public async Task Slow_provider_times_out_and_the_deposit_stays_pending()
    {
        using var provider = TestProvider.Start();
        // Every attempt times out at 200 ms, long before the 3 second stub answers. Three attempts fit well inside 2 seconds.
        TestProvider.AcceptCharges(provider, delay: TimeSpan.FromSeconds(3));
        await using var host = factory.WithProvider(
            provider,
            ("Provider:Resilience:AttemptTimeout:Timeout", "00:00:00.200"),
            ("Provider:Resilience:TotalRequestTimeout:Timeout", "00:00:02"));
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();

        var response = await alice.DepositAsync(TestDeposits.Body(account, 10_00), key);

        await AssertProviderUnavailableAsync(response);
        Assert.Equal(AttemptsPerRequest, (await provider.WaitForChargeRequestsAsync(AttemptsPerRequest)).Count);
        AssertPendingWithoutCharge(Assert.Single(await host.DepositsForKeyAsync(user.Id, key)));
    }

    [Fact]
    public async Task Retry_after_an_outage_reuses_the_deposit_and_sends_the_same_provider_key()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TestDeposits.Body(account, 10_00);

        var duringOutage = await alice.DepositAsync(body, key);
        TestProvider.AcceptCharges(provider);
        var retry = await alice.DepositAsync(body, key);
        var deposit = await retry.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, duringOutage.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.False(retry.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(deposit.Id, Assert.Single(await host.DepositsForKeyAsync(user.Id, key)).Id);
        var requests = provider.ChargeRequests();
        Assert.Equal(AttemptsPerRequest + 1, requests.Count);
        Assert.All(requests, r => Assert.Equal(deposit.Id.ToString(), r.IdempotencyKey));
    }

    [Fact]
    public async Task Retry_with_a_different_amount_after_an_outage_returns_422_without_calling_the_provider()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();

        var duringOutage = await alice.DepositAsync(TestDeposits.Body(account, 10_00), key);
        TestProvider.AcceptCharges(provider);
        var differentAmount = await alice.DepositAsync(TestDeposits.Body(account, 20_00), key);
        var problem = await differentAmount.Content.ReadFromJsonAsync<Problem>(_ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, duringOutage.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, differentAmount.StatusCode);
        Assert.Equal(ProblemTypes.IdempotencyKeyReuse, problem!.Type);
        Assert.Equal(AttemptsPerRequest, provider.ChargeRequests().Count);
        var deposit = Assert.Single(await host.DepositsForKeyAsync(user.Id, key));
        Assert.Equal(10_00, deposit.Amount);
        AssertPendingWithoutCharge(deposit);
    }

    [Fact]
    public async Task Retry_that_finds_a_finished_deposit_returns_202_with_its_state_without_calling_the_provider()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        using var webhooks = host.CreateClient();
        var key = TestLedger.NewKey();
        var body = TestDeposits.Body(account, 10_00);

        await alice.DepositAsync(body, key);
        var pending = Assert.Single(await host.DepositsForKeyAsync(user.Id, key));
        var webhook = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(DepositDto.From(pending), chargeId: "ch_from_webhook"));
        TestProvider.AcceptCharges(provider);
        var retry = await alice.DepositAsync(body, key);
        var deposit = await retry.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(DepositStatus.Succeeded, deposit.Status);
        Assert.NotNull(deposit.TransactionId);
        Assert.Equal(AttemptsPerRequest, provider.ChargeRequests().Count);
        Assert.Equal(10_00, await host.BalanceAsync(account));
    }

    [Fact]
    public async Task Open_circuit_fails_fast_without_calling_the_provider()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(
            provider,
            ("Provider:Resilience:CircuitBreaker:MinimumThroughput", "3"),
            ("Provider:Resilience:CircuitBreaker:FailureRatio", "1"),
            ("Provider:Resilience:CircuitBreaker:BreakDuration", "00:00:30"));
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        var secondKey = TestLedger.NewKey();

        var opensCircuit = await alice.DepositAsync(TestDeposits.Body(account, 10_00), TestLedger.NewKey());
        var requestsBefore = provider.ChargeRequests().Count;
        var whileOpen = await alice.DepositAsync(TestDeposits.Body(account, 20_00), secondKey);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, opensCircuit.StatusCode);
        Assert.Equal(AttemptsPerRequest, requestsBefore);
        await AssertProviderUnavailableAsync(whileOpen);
        Assert.Equal(requestsBefore, provider.ChargeRequests().Count);
        AssertPendingWithoutCharge(Assert.Single(await host.DepositsForKeyAsync(user.Id, secondKey)));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(422)]
    public async Task Provider_rejection_marks_the_deposit_failed_and_returns_422(int statusCode)
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, statusCode);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TestDeposits.Body(account, 10_00);

        var response = await alice.DepositAsync(body, key);
        var problem = await response.Content.ReadFromJsonAsync<Problem>(_ct);
        var replay = await alice.DepositAsync(body, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ProblemTypes.DepositRejected, problem!.Type);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Single(provider.ChargeRequests());
        var deposit = Assert.Single(await host.DepositsForKeyAsync(user.Id, key));
        Assert.Equal(DepositStatus.Failed, deposit.Status);
        Assert.Equal(0, await host.BalanceAsync(account));
    }

    // A wrong base URL (404), wrong credentials at a gateway (401, 403), a request with the same key still in flight
    // (409) or a charge that already exists for this reference with other values (422) say nothing about the charge.
    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(422)]
    public async Task Provider_answer_that_is_not_a_decline_leaves_the_deposit_pending_and_returns_503(int statusCode)
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, statusCode);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TestDeposits.Body(account, 10_00);

        var response = await alice.DepositAsync(body, key);
        await AssertProviderUnavailableAsync(response);
        AssertPendingWithoutCharge(Assert.Single(await host.DepositsForKeyAsync(user.Id, key)));
        Assert.Equal(0, await host.BalanceAsync(account));

        TestProvider.AcceptCharges(provider);
        var retry = await alice.DepositAsync(body, key);
        var deposit = await retry.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.False(retry.Headers.Contains(IdempotencyHeaders.Replayed));
        var requests = provider.ChargeRequests();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal(deposit.Id.ToString(), r.IdempotencyKey));
    }

    [Fact]
    public async Task Webhook_that_arrives_before_the_provider_responds_still_completes_the_deposit_once()
    {
        using var provider = TestProvider.Start();
        TestProvider.AcceptCharges(provider, delay: TimeSpan.FromSeconds(1));
        await using var host = factory.WithProvider(provider, ("Provider:Resilience:AttemptTimeout:Timeout", "00:00:04"));
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        using var webhooks = host.CreateClient();
        var key = TestLedger.NewKey();

        var post = alice.DepositAsync(TestDeposits.Body(account, 10_00), key);
        var pending = await WaitForDepositAsync(host, user.Id, key);
        var webhook = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(DepositDto.From(pending)));
        var response = await post;
        var deposit = await response.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(DepositStatus.Succeeded, deposit.Status);
        Assert.Equal(10_00, await host.BalanceAsync(account));
        Assert.Equal(1, await host.EntryCountAsync(account));
        Assert.Equal($"ch_{deposit.Id}", (await host.FindDepositAsync(deposit.Id))!.ProviderChargeId);
    }

    private static async Task AssertProviderUnavailableAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<Problem>(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(ProblemTypes.ProviderUnavailable, problem!.Type);
        Assert.NotNull(response.Headers.RetryAfter?.Delta);
    }

    private static void AssertPendingWithoutCharge(Deposit deposit)
    {
        Assert.Equal(DepositStatus.Pending, deposit.Status);
        Assert.Null(deposit.ProviderChargeId);
        Assert.Null(deposit.LedgerTransactionId);
    }

    private static async Task<Deposit> WaitForDepositAsync(WebApplicationFactory<Program> host, Guid userId, string key)
    {
        for (var i = 0; i < 100; i++)
        {
            if ((await host.DepositsForKeyAsync(userId, key)).SingleOrDefault() is { } deposit)
            {
                return deposit;
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException("The deposit was never created.");
    }

    private static async Task<(HttpClient Client, Guid Account)> ArrangeAsync(WebApplicationFactory<Program> host)
    {
        var (client, _, account) = await ArrangeWithUserAsync(host);
        return (client, account);
    }

    private static async Task<(HttpClient Client, TestUser User, Guid Account)> ArrangeWithUserAsync(WebApplicationFactory<Program> host)
    {
        var (client, user) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var account = await client.CreateAccountAsync("Savings");
        return (client, user, account.Id);
    }
}