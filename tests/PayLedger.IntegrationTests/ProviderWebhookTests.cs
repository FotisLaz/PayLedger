using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PayLedger.Api.Concurrency;
using PayLedger.Api.History;
using PayLedger.Core.Deposits;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Reconciliation;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ProviderWebhookTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Succeeded_webhook_credits_the_account_and_debits_provider_settlement()
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();
        var settlementBefore = (await factory.SettlementAccountAsync("EUR"))?.Balance ?? 0;

        var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit));
        var settlement = await factory.SettlementAccountAsync("EUR");
        var current = await alice.GetFromJsonAsync<DepositDto>($"{TestDeposits.DepositsUrl}/{deposit.Id}", TestJson.Options, _ct);
        var history = await alice.GetFromJsonAsync<AccountHistoryResponse>(
            $"/api/v1/accounts/{account}/history?type=Deposit", TestJson.Options, _ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(25_00, await factory.BalanceAsync(account));
        Assert.Equal(settlementBefore - 25_00, settlement!.Balance);
        Assert.Null(settlement.OwnerId);
        Assert.Equal(Account.SystemOverdraftLimit, settlement.OverdraftLimit);
        Assert.Equal(DepositStatus.Succeeded, current!.Status);
        Assert.NotNull(current.CompletedAt);
        var entry = Assert.Single(history!.Items);
        Assert.Equal(LedgerTransactionType.Deposit, entry.Type);
        Assert.Equal(25_00, entry.Amount);
        Assert.Equal(current.TransactionId, entry.TransactionId);
        await AssertReconciledAsync(account, settlement.Id);
    }

    [Fact]
    public async Task Failed_webhook_marks_the_deposit_failed_and_moves_no_money()
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();

        var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit, TestWebhooks.Failed));
        var current = await factory.FindDepositAsync(deposit.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DepositStatus.Failed, current!.Status);
        Assert.Equal("card_declined", current.FailureReason);
        Assert.Null(current.LedgerTransactionId);
        Assert.Equal(0, await factory.BalanceAsync(account));
        Assert.Equal(0, await factory.EntryCountAsync(account));
    }

    [Fact]
    public async Task Webhook_for_a_deposit_without_a_charge_id_attaches_the_event_charge_and_resolves_it()
    {
        var (alice, user) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var webhooks = factory.CreateClient();
        var account = await alice.CreateAccountAsync("Savings");
        var deposit = await InsertPendingDepositAsync(account.Id, user.Id, 15_00);

        var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit, chargeId: "ch_only_in_webhook"));
        var current = await factory.FindDepositAsync(deposit.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DepositStatus.Succeeded, current!.Status);
        Assert.Equal("ch_only_in_webhook", current.ProviderChargeId);
        Assert.Equal(15_00, await factory.BalanceAsync(account.Id));
    }

    [Fact]
    public async Task Webhook_with_a_different_charge_id_is_ignored()
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();

        var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit, chargeId: "ch_someone_else"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertStillPendingAsync(deposit, account);
    }

    [Fact]
    public async Task Webhook_with_a_different_amount_is_ignored()
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();

        var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit, amount: 2_500_00));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertStillPendingAsync(deposit, account);
    }

    [Fact]
    public async Task Replayed_webhook_returns_200_and_credits_once()
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();
        var webhookEvent = TestWebhooks.Event(deposit);

        var first = await webhooks.SendWebhookAsync(factory.WebhookSecret, webhookEvent);
        var replay = await webhooks.SendWebhookAsync(factory.WebhookSecret, webhookEvent);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(25_00, await factory.BalanceAsync(account));
        Assert.Equal(1, await factory.EntryCountAsync(account));
        Assert.Equal(1, await ProcessedEventCountAsync(deposit.Id));
    }

    // Regression test for the 2026-12-04 deadlock postmortem. Duplicates must wait on the event id and stop there, so
    // they never reach the accounts and never need the deadlock retry. Several rounds with jitter make the race likely.
    [Fact]
    public async Task Parallel_deliveries_of_the_same_event_credit_once_without_touching_the_accounts()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var (alice, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var webhooks = host.CreateClient();

        for (var round = 0; round < 5; round++)
        {
            var account = await alice.CreateAccountAsync($"Savings {round}");
            var deposit = await alice.CreateDepositAsync(account.Id, 25_00);
            var webhookEvent = TestWebhooks.Event(deposit);

            var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
            {
                await Task.Delay(Random.Shared.Next(0, 40), _ct);
                return await webhooks.SendWebhookAsync(factory.WebhookSecret, webhookEvent);
            }));

            Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
            Assert.Equal(25_00, await host.BalanceAsync(account.Id));
            Assert.Equal(1, await host.EntryCountAsync(account.Id));
            Assert.Equal(1, await ProcessedEventCountAsync(deposit.Id));
        }

        Assert.Empty(logs.For<OptimisticRetry>());
    }

    // Every success debits the same settlement row. A currency no other test uses makes its balance this test's alone,
    // and the first webhooks also race to create that settlement account.
    [Fact]
    public async Task Parallel_webhooks_for_different_deposits_each_credit_once_and_move_settlement_by_the_total()
    {
        const string currency = "NOK";
        const int count = 12;
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var webhooks = factory.CreateClient();
        var deposits = new List<DepositDto>();
        for (var i = 1; i <= count; i++)
        {
            var account = await alice.CreateAccountAsync($"Savings {i}", currency);
            deposits.Add(await alice.CreateDepositAsync(account.Id, i * 1_00, currency));
        }

        var statuses = await Task.WhenAll(deposits.Select(d => DeliverUntilAcceptedAsync(webhooks, TestWebhooks.Event(d))));
        var settlement = await factory.SettlementAccountAsync(currency);

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.OK, s));
        foreach (var deposit in deposits)
        {
            Assert.Equal(deposit.Amount, await factory.BalanceAsync(deposit.AccountId));
            Assert.Equal(1, await factory.EntryCountAsync(deposit.AccountId));
        }

        Assert.Equal(-deposits.Sum(d => d.Amount), settlement!.Balance);
        await AssertReconciledAsync([.. deposits.Select(d => d.AccountId), settlement.Id]);
    }

    [Fact]
    public async Task Webhook_with_a_bad_signature_returns_401_and_changes_nothing()
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();

        var wrongSecret = await webhooks.SendWebhookAsync(new string('x', 48), TestWebhooks.Event(deposit));
        var noSignature = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit), signature: string.Empty);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongSecret.StatusCode);
        Assert.Equal("application/problem+json", wrongSecret.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.Unauthorized, noSignature.StatusCode);
        await AssertStillPendingAsync(deposit, account);
    }

    [Fact]
    public async Task Webhook_with_a_stale_timestamp_returns_401_and_changes_nothing()
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();

        var response = await webhooks.SendWebhookAsync(
            factory.WebhookSecret, TestWebhooks.Event(deposit), sentAt: DateTimeOffset.UtcNow.AddMinutes(-10));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await AssertStillPendingAsync(deposit, account);
    }

    [Fact]
    public async Task Late_event_for_a_finished_deposit_is_ignored()
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();

        var succeeded = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit));
        var lateFailure = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit, TestWebhooks.Failed));
        var current = await factory.FindDepositAsync(deposit.Id);

        Assert.Equal(HttpStatusCode.OK, succeeded.StatusCode);
        Assert.Equal(HttpStatusCode.OK, lateFailure.StatusCode);
        Assert.Equal(DepositStatus.Succeeded, current!.Status);
        Assert.Null(current.FailureReason);
        Assert.Equal(25_00, await factory.BalanceAsync(account));
        Assert.Equal(2, await ProcessedEventCountAsync(deposit.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Webhook_with_an_unknown_deposit_reference_returns_200_and_changes_nothing(bool referenceIsAGuid)
    {
        var (alice, account, deposit) = await ArrangeAsync(25_00);
        using var _ = alice;
        using var webhooks = factory.CreateClient();
        var webhookEvent = TestWebhooks.Event(deposit);
        webhookEvent["reference"] = referenceIsAGuid ? Guid.NewGuid().ToString() : "not-a-deposit";

        var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, webhookEvent);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(await EventRecordedAsync((string)webhookEvent["id"]!));
        await AssertStillPendingAsync(deposit, account);
    }

    [Fact]
    public async Task Signed_webhook_with_a_malformed_payload_returns_400()
    {
        using var webhooks = factory.CreateClient();

        var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, new { id = "evt_1", type = TestWebhooks.Succeeded });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<(HttpClient Client, Guid Account, DepositDto Deposit)> ArrangeAsync(long amount)
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var account = await client.CreateAccountAsync("Savings");
        var deposit = await client.CreateDepositAsync(account.Id, amount);
        return (client, account.Id, deposit);
    }

    // The provider redelivers on a 503, which is what a webhook that ran out of concurrency retries returns.
    private async Task<HttpStatusCode> DeliverUntilAcceptedAsync(HttpClient webhooks, object webhookEvent)
    {
        for (var attempt = 0; ; attempt++)
        {
            var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, webhookEvent);
            if (response.StatusCode != HttpStatusCode.ServiceUnavailable || attempt == 20)
            {
                return response.StatusCode;
            }
        }
    }

    private async Task<DepositDto> InsertPendingDepositAsync(Guid accountId, Guid userId, long amount)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == accountId, _ct);
        var deposit = Deposit.Request(account, new Money(amount, account.Currency), userId, TestLedger.NewKey(), time);
        db.Deposits.Add(deposit);
        await db.SaveChangesAsync(_ct);
        return DepositDto.From(deposit);
    }

    private async Task AssertStillPendingAsync(DepositDto deposit, Guid account)
    {
        var current = await factory.FindDepositAsync(deposit.Id);
        Assert.Equal(DepositStatus.Pending, current!.Status);
        Assert.Equal(0, await factory.BalanceAsync(account));
        Assert.Equal(0, await factory.EntryCountAsync(account));
    }

    private async Task<int> ProcessedEventCountAsync(Guid depositId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.ProcessedWebhookEvents.CountAsync(e => e.DepositId == depositId, _ct);
    }

    private async Task<bool> EventRecordedAsync(string eventId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.ProcessedWebhookEvents.AnyAsync(e => e.EventId == eventId, _ct);
    }

    // Checks only this test's accounts and the transactions that touch them, as in ReconciliationTests.
    private async Task AssertReconciledAsync(params Guid[] accountIds)
    {
        var (admin, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Admin);
        using var _ = admin;
        var report = await admin.GetFromJsonAsync<ReconciliationReport>("/api/v1/reconciliation", TestJson.Options, _ct);

        await using var scope = factory.Services.CreateAsyncScope();
        var transactionIds = await scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>().LedgerEntries
            .Where(e => accountIds.Contains(e.AccountId))
            .Select(e => e.TransactionId)
            .Distinct()
            .ToListAsync(_ct);

        Assert.NotEmpty(transactionIds);
        Assert.DoesNotContain(report!.AccountMismatches, m => accountIds.Contains(m.AccountId));
        Assert.DoesNotContain(report.UnbalancedTransactions, t => transactionIds.Contains(t.TransactionId));
    }
}