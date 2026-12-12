using System.Net;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PayLedger.Api.Concurrency;
using PayLedger.Api.Deposits;
using PayLedger.Core.Deposits;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

using WireMock.Server;

namespace PayLedger.IntegrationTests;

// The worker's loop is off. Each test has its own WireMock provider, runs RunOnceAsync itself and moves TestClock
// forward instead of waiting; the clock goes back at the end so the next test's deposits start fresh.
[Collection(DepositRecoveryCollection.Name)]
public sealed class DepositRecoveryTests(ApiFactory factory) : IDisposable
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public void Dispose() => factory.Clock.Reset();

    [Fact]
    public async Task Deposit_whose_webhook_was_lost_is_succeeded_by_the_recovery_worker()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", 25_00));

        await host.RecoverAsync();
        var young = await host.DepositAsync(deposit.Id);
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();
        var recovered = await host.DepositAsync(deposit.Id);

        Assert.Equal(DepositStatus.Pending, young.Status);
        Assert.Equal(DepositStatus.Succeeded, recovered.Status);
        Assert.Equal($"ch_{deposit.Id}", recovered.ProviderChargeId);
        Assert.Equal((25_00, 25_00, 1), await host.LedgerOfAsync(account));
        Assert.Equal(0, await host.TransactionSumAsync(recovered.LedgerTransactionId!.Value));
        Assert.Single(provider.LookedUpReferences(), deposit.Id.ToString());
    }

    [Fact]
    public async Task Deposit_the_provider_reports_failed_is_marked_failed()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "failed", 25_00, failureReason: "card_declined"));

        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();
        var recovered = await host.DepositAsync(deposit.Id);

        Assert.Equal(DepositStatus.Failed, recovered.Status);
        Assert.Equal("card_declined", recovered.FailureReason);
        Assert.Equal((0, 0, 0), await host.LedgerOfAsync(account));
    }

    [Fact]
    public async Task Deposit_the_provider_reports_pending_is_checked_again_after_the_backoff()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "pending", 25_00));

        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();
        await host.RecoverAsync();
        var checkedOnce = await host.DepositAsync(deposit.Id);
        var lookupsBeforeBackoff = provider.LookedUpReferences().Count(r => r == deposit.Id.ToString());

        // The first recheck waits 30 to 60 seconds.
        factory.Clock.Advance(TimeSpan.FromSeconds(61));
        await host.RecoverAsync();

        Assert.Equal(DepositStatus.Pending, checkedOnce.Status);
        Assert.Equal(1, checkedOnce.RecoveryChecks);
        Assert.InRange(checkedOnce.NextCheckAt - factory.Clock.GetUtcNow(), TimeSpan.FromSeconds(-62), TimeSpan.Zero);
        Assert.Equal(1, lookupsBeforeBackoff);
        Assert.Equal(2, provider.LookedUpReferences().Count(r => r == deposit.Id.ToString()));
    }

    // The circuit opens on the failed POSTs. While it's open, the lookup fails without reaching the provider and
    // counts as unavailable, so the deposit stays Pending past the grace period.
    [Fact]
    public async Task Open_circuit_leaves_the_deposit_pending_without_asking_the_provider()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        TestLookups.AnswerLookups(provider, 503);
        await using var host = factory.WithProvider(
            provider,
            ("Provider:Resilience:CircuitBreaker:MinimumThroughput", "3"),
            ("Provider:Resilience:CircuitBreaker:FailureRatio", "1"),
            ("Provider:Resilience:CircuitBreaker:BreakDuration", "00:00:30"));
        var (alice, user, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await host.CreateUnchargedDepositAsync(alice, user.Id, account, 25_00);
        factory.Clock.Advance(TestRecovery.NotFoundGrace + TimeSpan.FromMinutes(1));

        // The break may be over on the moved clock, so a second deposit opens the circuit again just before the run.
        var reopens = await alice.DepositAsync(TestDeposits.Body(account, 1_00), TestLedger.NewKey());
        var report = await host.RecoverAsync();
        var after = await host.DepositAsync(deposit.Id);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, reopens.StatusCode);
        Assert.True(report.Unavailable >= 1);
        Assert.DoesNotContain(deposit.Id.ToString(), provider.LookedUpReferences());
        Assert.Equal(DepositStatus.Pending, after.Status);
        Assert.Null(after.FailureReason);
        Assert.True(after.NextCheckAt > factory.Clock.GetUtcNow());
    }

    // A deposit without a charge id is the one "not found" could fail, so an outage must never be read as that,
    // even long past the grace period.
    [Theory]
    [InlineData(503, false)]
    [InlineData(404, false)]
    [InlineData(200, true)]
    public async Task Provider_down_leaves_the_deposit_pending_and_never_failed(int statusCode, bool timesOut)
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await host.CreateUnchargedDepositAsync(alice, user.Id, account, 25_00);
        // ApiFactory times an attempt out after 1 second.
        TestLookups.AnswerLookups(provider, statusCode, delay: timesOut ? TimeSpan.FromSeconds(3) : null);

        factory.Clock.Advance(TestRecovery.NotFoundGrace + TimeSpan.FromMinutes(1));
        var report = await host.RecoverAsync();
        var after = await host.DepositAsync(deposit.Id);

        Assert.True(report.Unavailable >= 1);
        Assert.Equal(DepositStatus.Pending, after.Status);
        Assert.Null(after.FailureReason);
        Assert.True(after.NextCheckAt > factory.Clock.GetUtcNow());
        Assert.Equal((0, 0, 0), await host.LedgerOfAsync(account));
    }

    [Fact]
    public async Task Unknown_deposit_stays_pending_within_the_grace_period()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await host.CreateUnchargedDepositAsync(alice, user.Id, account, 25_00);
        TestLookups.KnowNoCharges(provider);

        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();

        Assert.Equal(DepositStatus.Pending, (await host.DepositAsync(deposit.Id)).Status);
        Assert.Contains(deposit.Id.ToString(), provider.LookedUpReferences());
    }

    [Fact]
    public async Task Unknown_deposit_without_a_charge_id_is_failed_after_the_grace_period()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await host.CreateUnchargedDepositAsync(alice, user.Id, account, 25_00);
        TestLookups.KnowNoCharges(provider);

        factory.Clock.Advance(TestRecovery.NotFoundGrace + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();
        var after = await host.DepositAsync(deposit.Id);

        Assert.Equal(DepositStatus.Failed, after.Status);
        Assert.Equal(Deposit.ChargeNotFoundReason, after.FailureReason);
        Assert.Equal((0, 0, 0), await host.LedgerOfAsync(account));
        Assert.Single(await host.OutboxMessagesAsync(Core.Outbox.WebhookEventTypes.DepositFailed, deposit.Id));
    }

    // The provider accepted this charge, so money may have moved. Only a person can decide what happened.
    [Fact]
    public async Task Unknown_deposit_with_a_charge_id_stays_pending_past_the_grace_period()
    {
        var logs = new CapturingLoggerProvider();
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider).WithWebHostBuilder(b =>
            b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.KnowNoCharges(provider);

        using var metrics = new MetricCapture(host.Services);

        factory.Clock.Advance(TestRecovery.NotFoundGrace + TimeSpan.FromMinutes(1));
        await host.RecoverAsync();
        var after = await host.DepositAsync(deposit.Id);

        Assert.Equal(DepositStatus.Pending, after.Status);
        Assert.Equal($"ch_{deposit.Id}", after.ProviderChargeId);
        Assert.True(after.NextCheckAt > factory.Clock.GetUtcNow());
        // Pending deposits left by earlier tests in this database can log the same error, so only this one counts.
        var error = Assert.Single(
            logs.For<DepositRecoveryWorker>(), l => l.Level == LogLevel.Error && l.Message.Contains(deposit.Id.ToString(), StringComparison.Ordinal));
        Assert.Contains($"ch_{deposit.Id}", error.Message, StringComparison.Ordinal);
        var overdue = await host.OverdueDepositIdsAsync(factory.Clock.GetUtcNow() - TestRecovery.MinAge);
        Assert.Contains(deposit.Id, overdue);
        Assert.Equal(overdue.Count, Assert.Single(metrics.Observe("deposits_pending_overdue")).Value);
    }

    // The Azure alerts read this line, so its wording is part of the contract with infra/apps.bicep.
    [Fact]
    public async Task Overdue_deposits_are_logged_once_a_minute_however_often_they_are_counted()
    {
        var logs = new CapturingLoggerProvider();
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider).WithWebHostBuilder(b =>
            b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));

        await host.RecoverAsync();
        await host.RecoverAsync();
        var firstMinute = Lines();
        factory.Clock.Advance(TimeSpan.FromMinutes(1));
        await host.RecoverAsync();

        Assert.Equal(1, firstMinute);
        Assert.Equal(2, Lines());

        int Lines() => logs.For<DepositRecoveryWorker>().Count(l => l.Message.StartsWith("Overdue deposits: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Late_charge_after_a_not_found_failure_never_credits()
    {
        var logs = new CapturingLoggerProvider();
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider).WithWebHostBuilder(b =>
            b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var (alice, user, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await host.CreateUnchargedDepositAsync(alice, user.Id, account, 25_00);
        TestLookups.KnowNoCharges(provider);
        factory.Clock.Advance(TestRecovery.NotFoundGrace + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();

        using var webhooks = host.CreateClient();
        var late = await webhooks.SendWebhookAsync(
            factory.WebhookSecret, TestWebhooks.Event(DepositDto(deposit), chargeId: "ch_late"), sentAt: factory.Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        Assert.Equal(DepositStatus.Failed, (await host.DepositAsync(deposit.Id)).Status);
        Assert.Equal((0, 0, 0), await host.LedgerOfAsync(account));
        var error = Assert.Single(
            logs.For<DepositResolver>(), l => l.Level == LogLevel.Error && l.Message.Contains(deposit.Id.ToString(), StringComparison.Ordinal));
        Assert.Contains("ch_late", error.Message, StringComparison.Ordinal);
    }

    // The worker reads the deposit, then the webhook credits it before the worker saves. The worker's save conflicts
    // on the deposit's rowversion, it reloads, finds the deposit Succeeded and changes nothing.
    [Fact]
    public async Task Worker_that_loses_the_race_to_a_webhook_credits_nothing()
    {
        var logs = new CapturingLoggerProvider();
        var hook = new CommandHook();
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        await using var worker = host.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(logs);
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(hook));
        }));
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;
        using var webhooks = host.CreateClient();
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", 25_00));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        HttpStatusCode? webhookStatus = null;
        hook.Arm(IsTrackedDepositLoad, async () =>
            webhookStatus = (await webhooks.SendWebhookAsync(
                factory.WebhookSecret, TestWebhooks.Event(deposit), sentAt: factory.Clock.GetUtcNow())).StatusCode);
        var report = await worker.RecoverAsync();

        Assert.Equal(HttpStatusCode.OK, webhookStatus);
        Assert.Equal(1, report.AlreadyFinal);
        Assert.NotEmpty(logs.For<OptimisticRetry>());
        Assert.Equal(DepositStatus.Succeeded, (await host.DepositAsync(deposit.Id)).Status);
        Assert.Equal((25_00, 25_00, 1), await host.LedgerOfAsync(account));
    }

    // The other order: the webhook has written its event id and read the deposit when the worker credits it.
    [Fact]
    public async Task Webhook_that_loses_the_race_to_the_worker_credits_nothing()
    {
        var hook = new CommandHook();
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        await using var receiver = host.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(hook))));
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;
        using var webhooks = receiver.CreateClient();
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", 25_00));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        RecoveryReport? report = null;
        hook.Arm(IsTrackedDepositLoad, async () => report = await host.RecoverAsync());
        var webhook = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit), sentAt: factory.Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        Assert.Equal(1, report?.Succeeded);
        Assert.Equal(DepositStatus.Succeeded, (await host.DepositAsync(deposit.Id)).Status);
        Assert.Equal((25_00, 25_00, 1), await host.LedgerOfAsync(account));
    }

    [Fact]
    public async Task Webhooks_and_the_worker_racing_on_10_deposits_credit_each_once()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, _, _) = await ArrangeAsync(host);
        using var _ = alice;
        using var webhooks = host.CreateClient();
        var deposits = new List<(Guid Account, Infrastructure.Deposits.DepositDto Deposit)>();
        for (var i = 0; i < 10; i++)
        {
            var account = await alice.CreateAccountAsync($"Race {i}");
            var deposit = await alice.CreateDepositAsync(account.Id, 10_00 + i);
            TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", 10_00 + i));
            deposits.Add((account.Id, deposit));
        }

        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        var sentAt = factory.Clock.GetUtcNow();
        var webhookCalls = deposits.Select(d => webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(d.Deposit), sentAt: sentAt));
        await Task.WhenAll([host.RecoverAsync(), .. webhookCalls]);

        // A webhook or a worker save that kept conflicting on the settlement account leaves its deposit for the next run.
        factory.Clock.Advance(TestRecovery.ClaimLease + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();

        foreach (var (account, deposit) in deposits)
        {
            Assert.Equal(DepositStatus.Succeeded, (await host.DepositAsync(deposit.Id)).Status);
            Assert.Equal((deposit.Amount, deposit.Amount, 1), await host.LedgerOfAsync(account));
        }
    }

    [Fact]
    public async Task Two_workers_running_at_once_check_each_deposit_once()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        await using var first = host.WithWebHostBuilder(b => b.UseSetting("DepositRecovery:BatchSize", "5"));
        await using var second = host.WithWebHostBuilder(b => b.UseSetting("DepositRecovery:BatchSize", "5"));
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;

        // Both workers run once before the deposits are due, so both have started.
        await first.RecoverAsync();
        await second.RecoverAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            var deposit = await alice.CreateDepositAsync(account, 1_00);
            TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "pending", 1_00), delay: TimeSpan.FromMilliseconds(100));
            ids.Add(deposit.Id);
        }

        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        var reports = await Task.WhenAll(Task.Run(first.RecoverAsync, _ct), Task.Run(second.RecoverAsync, _ct));

        var looked = provider.LookedUpReferences();
        Assert.All(ids, id => Assert.Single(looked, id.ToString()));
        Assert.All(reports, r => Assert.True(r.Claimed > 0, $"A worker claimed nothing: {string.Join(" / ", reports.Select(x => x.ToString()))}"));
    }

    // A claim held open in a transaction must leave the other due deposits claimable.
    [Fact]
    public async Task Second_worker_claims_other_deposits_while_a_claim_is_held_open()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;
        for (var i = 0; i < 10; i++)
        {
            await alice.CreateDepositAsync(account, 1_00);
        }

        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await using var firstScope = host.Services.CreateAsyncScope();
        var db = firstScope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var (held, first) = await db.HoldAsync(() => firstScope.ServiceProvider.GetRequiredService<DepositRecoveryStore>()
            .ClaimAsync(5, TestRecovery.MinAge, TestRecovery.ClaimLease, _ct));
        await using var _2 = held;

        await using var secondScope = host.Services.CreateAsyncScope();
        var second = await secondScope.ServiceProvider.GetRequiredService<DepositRecoveryStore>()
            .ClaimAsync(5, TestRecovery.MinAge, TestRecovery.ClaimLease, _ct);
        await held.RollbackAsync(_ct);

        Assert.Equal(5, first.Count);
        Assert.Equal(5, second.Count);
        Assert.Empty(first.Intersect(second));
    }

    [Fact]
    public async Task Worker_runs_at_most_the_configured_number_of_lookups_at_once()
    {
        var lookupTime = TimeSpan.FromMilliseconds(300);
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider, ("DepositRecovery:LookupConcurrency", "2"));
        var (alice, _, account) = await ArrangeAsync(host);
        using var _ = alice;
        TestLookups.AnswerLookups(provider, 200, delay: lookupTime);
        for (var i = 0; i < 6; i++)
        {
            var deposit = await alice.CreateDepositAsync(account, 1_00);
            TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "pending", 1_00), delay: lookupTime);
        }

        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();

        // Each lookup takes 300 ms, so the lookups that started within 250 ms of one another ran together.
        var starts = provider.LogEntries
            .Where(e => e.RequestMessage?.Method == "GET")
            .Select(e => e.RequestMessage!.DateTime)
            .Order()
            .ToList();
        var peak = starts.Max(s => starts.Count(t => t >= s && t < s.AddMilliseconds(250)));
        Assert.True(starts.Count >= 6);
        Assert.Equal(2, peak);
    }

    // One deposit that throws while it's applied must not hold up the rest of its batch.
    [Fact]
    public async Task Deposit_that_fails_to_apply_leaves_the_rest_of_its_batch_to_resolve()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, _, _) = await ArrangeAsync(host);
        using var _ = alice;
        var deposits = new List<(Guid Account, Guid Deposit)>();
        for (var i = 0; i < 3; i++)
        {
            var account = await alice.CreateAccountAsync($"Batch {i}");
            var deposit = await alice.CreateDepositAsync(account.Id, 10_00);
            TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", 10_00));
            deposits.Add((account.Id, deposit.Id));
        }

        var failing = new FailingDepositLoad([.. deposits.Select(d => d.Deposit)]);
        var logs = new CapturingLoggerProvider();
        var capture = new TelemetryCapture();
        await using var worker = capture.Attach(host, b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(logs);
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(failing));
        }));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        var report = await worker.Services.GetRequiredService<DepositRecoveryWorker>().RunOnceAsync(_ct);

        var broken = Assert.NotNull(failing.FailedDeposit);
        foreach (var (account, deposit) in deposits.Where(d => d.Deposit != broken))
        {
            Assert.Equal(DepositStatus.Succeeded, (await host.DepositAsync(deposit)).Status);
            Assert.Equal((10_00, 10_00, 1), await host.LedgerOfAsync(account));
        }

        Assert.Equal(DepositStatus.Pending, (await host.DepositAsync(broken)).Status);
        Assert.Equal(1, report?.Errored);
        var run = Assert.Single(capture.Spans, s => s.DisplayName == DepositRecoveryWorker.SpanName);
        Assert.Equal(1, run.GetTagItem("payledger.recovery.errored"));
        var error = Assert.Single(
            logs.For<DepositRecoveryWorker>(), l => l.Level == LogLevel.Error && l.Message.Contains(broken.ToString(), StringComparison.Ordinal));
        Assert.Contains(nameof(SimulatedDatabaseFailure), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Simulated database failure.", error.Message, StringComparison.Ordinal);
        Assert.Null(error.Exception);
    }

    [Fact]
    public async Task Recovery_run_with_the_database_unreachable_logs_an_error_without_sql_server_text()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(b => b
            .UseUnreachableDatabase()
            .ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));

        var failed = await host.Services.GetRequiredService<DepositRecoveryWorker>().RunOnceAsync(_ct);

        Assert.Null(failed);
        var error = Assert.Single(logs.For<DepositRecoveryWorker>(), l => l.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Null(error.Exception);
        Assert.Contains("SqlException", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("network", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static WireMockServer AcceptingProvider()
    {
        var provider = TestProvider.Start();
        TestProvider.AcceptCharges(provider);
        return provider;
    }

    // The deposit loaded for tracking, with its rowversion, inside a save. Not the claim, not a projection.
    private static bool IsTrackedDepositLoad(string sql) =>
        sql.Contains("FROM [Deposits] AS [d]", StringComparison.Ordinal) && sql.Contains("[RowVersion]", StringComparison.Ordinal);

    private static Infrastructure.Deposits.DepositDto DepositDto(Deposit deposit) => Infrastructure.Deposits.DepositDto.From(deposit);

    private static async Task<(HttpClient Client, TestUser User, Guid Account)> ArrangeAsync(WebApplicationFactory<Program> host)
    {
        var (client, user) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var account = await client.CreateAccountAsync("Savings");
        return (client, user, account.Id);
    }
}