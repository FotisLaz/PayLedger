using System.Net;

using Microsoft.AspNetCore.Mvc.Testing;

using PayLedger.Api.Idempotency;
using PayLedger.Core.Deposits;
using PayLedger.Core.Users;
using PayLedger.IntegrationTests.Support;

using WireMock.Server;

namespace PayLedger.IntegrationTests;

// A client retrying POST /deposits with the same Idempotency-Key once the recovery worker owns the deposit. The
// provider is only called while the deposit is younger than MinAge; after that the worker decides, and the retry
// answers with the deposit's current state.
[Collection(DepositRecoveryCollection.Name)]
public sealed class DepositRecoveryRetryTests(ApiFactory factory) : IDisposable
{
    private const int AttemptsPerRequest = 3;

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public void Dispose() => factory.Clock.Reset();

    [Fact]
    public async Task Retry_just_under_the_minimum_age_still_calls_the_provider_with_the_same_key()
    {
        using var provider = TestProvider.Start();
        await using var host = factory.WithProvider(provider);
        var (alice, key, body, deposit) = await UnchargedDepositAsync(host, provider);
        using var _ = alice;

        TestProvider.AcceptCharges(provider);
        factory.Clock.Advance(TestRecovery.MinAge - TimeSpan.FromSeconds(10));
        var retry = await alice.DepositAsync(body, key);

        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        var request = Assert.Single(provider.ChargeRequests());
        Assert.Equal(deposit.Id.ToString(), request.IdempotencyKey);
        Assert.Equal($"ch_{deposit.Id}", (await host.DepositAsync(deposit.Id)).ProviderChargeId);
    }

    [Fact]
    public async Task Retry_for_a_pending_deposit_older_than_the_minimum_age_returns_its_state_without_calling_the_provider()
    {
        using var provider = TestProvider.Start();
        await using var host = factory.WithProvider(provider);
        var (alice, key, body, deposit) = await UnchargedDepositAsync(host, provider);
        using var _ = alice;

        TestProvider.AcceptCharges(provider);
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        var retry = await alice.DepositAsync(body, key);

        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(DepositStatus.Pending, (await retry.ReadDepositAsync()).Status);
        Assert.Empty(provider.ChargeRequests());
        Assert.Null((await host.DepositAsync(deposit.Id)).ProviderChargeId);
    }

    // The worker has claimed the deposit and is waiting for the provider's answer when the retry comes in.
    [Fact]
    public async Task Retry_while_the_worker_holds_the_claim_does_not_call_the_provider()
    {
        using var provider = TestProvider.Start();
        await using var host = factory.WithProvider(provider);
        var (alice, key, body, deposit) = await UnchargedDepositAsync(host, provider);
        using var _ = alice;
        TestProvider.AcceptCharges(provider);
        // Under ApiFactory's 1 second attempt timeout, so the lookup answers, just slowly.
        TestLookups.KnowNoCharges(provider, delay: TimeSpan.FromMilliseconds(800));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        var worker = Task.Run(host.RecoverAsync, _ct);
        await WaitUntilClaimedAsync(host, deposit.Id);
        var retry = await alice.DepositAsync(body, key);
        await worker;

        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(DepositStatus.Pending, (await retry.ReadDepositAsync()).Status);
        Assert.Empty(provider.ChargeRequests());
        var after = await host.DepositAsync(deposit.Id);
        Assert.Equal(DepositStatus.Pending, after.Status);
        Assert.Null(after.ProviderChargeId);
    }

    [Fact]
    public async Task Retry_after_the_worker_failed_the_deposit_returns_its_final_state_without_calling_the_provider()
    {
        using var provider = TestProvider.Start();
        await using var host = factory.WithProvider(provider);
        var (alice, key, body, deposit) = await UnchargedDepositAsync(host, provider);
        using var _ = alice;
        TestProvider.AcceptCharges(provider);
        TestLookups.KnowNoCharges(provider);
        factory.Clock.Advance(TestRecovery.NotFoundGrace + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();

        var retry = await alice.DepositAsync(body, key);
        var state = await retry.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(DepositStatus.Failed, state.Status);
        Assert.Equal(Deposit.ChargeNotFoundReason, state.FailureReason);
        Assert.Empty(provider.ChargeRequests());
    }

    // One of the timed-out POSTs did create the charge, and the worker found it.
    [Fact]
    public async Task Retry_after_the_worker_succeeded_the_deposit_returns_its_final_state_without_calling_the_provider()
    {
        using var provider = TestProvider.Start();
        await using var host = factory.WithProvider(provider);
        var (alice, key, body, deposit) = await UnchargedDepositAsync(host, provider);
        using var _ = alice;
        TestProvider.AcceptCharges(provider);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", deposit.Amount));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();

        var retry = await alice.DepositAsync(body, key);
        var state = await retry.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(DepositStatus.Succeeded, state.Status);
        Assert.NotNull(state.TransactionId);
        Assert.Empty(provider.ChargeRequests());
        Assert.Equal((deposit.Amount, deposit.Amount, 1), await host.LedgerOfAsync(deposit.AccountId));
    }

    // The first request finished with a 202, so its response is stored and replayed byte for byte, whatever happened
    // to the deposit since. The current state is GET /deposits/{id}.
    [Fact]
    public async Task Replay_of_a_completed_first_request_after_recovery_returns_the_stored_response_without_calling_the_provider()
    {
        using var provider = TestProvider.Start();
        TestProvider.AcceptCharges(provider);
        await using var host = factory.WithProvider(provider);
        var (alice, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");
        var key = TestLedger.NewKey();
        var body = TestDeposits.Body(account.Id, 25_00);
        var first = await alice.DepositAsync(body, key);
        var firstBody = await first.Content.ReadAsStringAsync(_ct);
        var deposit = await first.ReadDepositAsync();
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", 25_00));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();

        var replay = await alice.DepositAsync(body, key);

        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(firstBody, await replay.Content.ReadAsStringAsync(_ct));
        Assert.Single(provider.ChargeRequests());
        Assert.Equal(DepositStatus.Succeeded, (await host.DepositAsync(deposit.Id)).Status);
    }

    // The first request got 503 after three POSTs. The returned deposit has no charge id, and the provider log is
    // cleared so each test counts only the calls after it.
    private async Task<(HttpClient Alice, string Key, object Body, Deposit Deposit)> UnchargedDepositAsync(
        WebApplicationFactory<Program> host, WireMockServer provider)
    {
        TestProvider.AnswerCharges(provider, 503);
        var (alice, user) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var account = await alice.CreateAccountAsync("Savings");
        var key = TestLedger.NewKey();
        var body = TestDeposits.Body(account.Id, 25_00);

        var first = await alice.DepositAsync(body, key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(AttemptsPerRequest, provider.ChargeRequests().Count);
        provider.ResetLogEntries();
        return (alice, key, body, Assert.Single(await host.DepositsForKeyAsync(user.Id, key)));
    }

    private async Task WaitUntilClaimedAsync(WebApplicationFactory<Program> host, Guid depositId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while ((await host.DepositAsync(depositId)).RecoveryChecks == 0)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The worker never claimed the deposit.");
            await Task.Delay(20, _ct);
        }
    }
}