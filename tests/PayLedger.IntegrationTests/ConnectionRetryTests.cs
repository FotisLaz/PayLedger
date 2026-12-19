using System.Globalization;
using System.Net;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using PayLedger.Api.Concurrency;
using PayLedger.Api.Idempotency;
using PayLedger.Core.Idempotency;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// A connection that drops before the commit, or after it but before its answer, is retried inside the request. The
// client sees one normal answer and money moves once.
[Collection(ApiCollection.Name)]
public class ConnectionRetryTests(ApiFactory factory)
{
    private const string EntryWrite = "INSERT INTO [LedgerEntries]";
    private const string ClaimWrite = "INSERT INTO [IdempotencyRecords]";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Transfer_whose_connection_drops_before_the_commit_runs_again_and_moves_money_once()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;

        faults.FailCommands(sql => sql.Contains(EntryWrite, StringComparison.Ordinal), once: true, SqlFailures.Dropped);
        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());

        Assert.Equal(1, faults.Fired);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await AssertMovedOnceAsync(host, source, destination);
    }

    [Fact]
    public async Task Transfer_whose_connection_drops_after_the_commit_returns_the_stored_201_and_moves_money_once()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        faults.DropAfterCommitOf(EntryWrite, SqlFailures.Dropped);
        var response = await alice.TransferAsync(body, key);
        var replay = await alice.TransferAsync(body, key);

        Assert.Equal(1, faults.Fired);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(await response.Content.ReadAsStringAsync(_ct), await replay.Content.ReadAsStringAsync(_ct));
        await AssertMovedOnceAsync(host, source, destination);
    }

    [Fact]
    public async Task Claim_that_committed_before_the_connection_dropped_goes_on_instead_of_blocking_its_key()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;

        faults.DropAfterCommand(ClaimWrite, SqlFailures.Dropped);
        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());

        Assert.Equal(1, faults.Fired);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await AssertMovedOnceAsync(host, source, destination);
    }

    [Fact]
    public async Task Reclaim_that_committed_before_the_connection_dropped_goes_on_instead_of_blocking_its_key()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        // The transfer fails and so does the release of its claim, which leaves a claim to expire.
        faults.FailCommands(sql =>
            sql.Contains(EntryWrite, StringComparison.Ordinal) || sql.StartsWith("DELETE", StringComparison.Ordinal));
        await alice.TransferAsync(body, key);
        faults.Clear();
        var before = faults.Fired;

        try
        {
            factory.Clock.Advance(IdempotencyRecord.Lease + TimeSpan.FromSeconds(1));
            faults.DropAfterCommand("SET [i].[ClaimToken]", SqlFailures.Dropped);
            var response = await alice.TransferAsync(body, key);

            Assert.Equal(before + 1, faults.Fired);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            await AssertMovedOnceAsync(host, source, destination);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    [Fact]
    public async Task Deposit_whose_connection_drops_after_both_commits_is_stored_and_charged_once()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, user) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");
        var key = TestLedger.NewKey();

        faults.DropAfterCommand("INSERT INTO [Deposits]", () =>
        {
            faults.DropAfterCommitOf("UPDATE [Deposits]", SqlFailures.Dropped);
            return SqlFailures.Dropped();
        });
        var response = await alice.DepositAsync(TestDeposits.Body(account.Id, 10_00), key);

        Assert.Equal(2, faults.Fired);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var deposit = Assert.Single(await host.DepositsForKeyAsync(user.Id, key));
        Assert.Equal($"ch_{deposit.Id}", deposit.ProviderChargeId);
        Assert.Single(factory.Provider.ChargeRequestsFor(deposit.Id));
    }

    // Before the commit, the event row is in the change tracker when the attempt fails. Had the second attempt kept it,
    // adding it again would throw. After the commit, the second attempt finds the event already stored.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provider_webhook_whose_connection_drops_credits_the_deposit_once(bool afterCommit)
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _1 = alice;
        var account = await alice.CreateAccountAsync("Savings");
        var deposit = await alice.CreateDepositAsync(account.Id, 25_00);
        using var provider = host.CreateClient();

        if (afterCommit)
        {
            faults.DropAfterCommitOf(EntryWrite, SqlFailures.Dropped);
        }
        else
        {
            faults.FailCommands(sql => sql.Contains(EntryWrite, StringComparison.Ordinal), once: true, SqlFailures.Dropped);
        }

        var response = await provider.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit));

        Assert.Equal(1, faults.Fired);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((25_00, 25_00, 1), await host.LedgerOfAsync(account.Id));
    }

    // EF Core counts deadlocks as transient too, but OptimisticRetry catches them before the strategy sees them. If both
    // layers retried them, the attempts would multiply.
    [Fact]
    public async Task Deadlock_is_retried_by_optimistic_retry_only()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;

        faults.FailCommands(sql => sql.Contains(EntryWrite, StringComparison.Ordinal), exception: Deadlock);
        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(OptimisticRetry.MaxAttempts, faults.Fired);
        Assert.Equal(100_00, await host.BalanceAsync(source));
    }

    // Four conflicts, a dropped connection, one more conflict. With a counter that started over after the dropped
    // connection, the transfer would go on for four more.
    [Fact]
    public async Task Dropped_connection_does_not_give_a_conflicting_transfer_new_attempts()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;

        faults.FailCommands(
            sql => sql.Contains(EntryWrite, StringComparison.Ordinal),
            exception: () => faults.Fired == OptimisticRetry.MaxAttempts - 1 ? SqlFailures.Dropped() : Deadlock());
        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(OptimisticRetry.MaxAttempts + 1, faults.Fired);
    }

    // The most a transfer can run with the default limits: 4 conflicts, 6 dropped connections and the fifth conflict.
    [Fact]
    public async Task Transfer_runs_at_most_11_times_when_conflicts_and_dropped_connections_mix()
    {
        var defaults = new DatabaseOptions();
        var faults = new FaultInjector();
        await using var host = WithFaults(faults, defaults.MaxRetryCount);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;

        const int conflictsFirst = OptimisticRetry.MaxAttempts - 1;
        faults.FailCommands(
            sql => sql.Contains(EntryWrite, StringComparison.Ordinal),
            exception: () => faults.Fired >= conflictsFirst && faults.Fired < conflictsFirst + defaults.MaxRetryCount
                ? SqlFailures.Dropped()
                : Deadlock());
        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(11, faults.Fired);
        Assert.Equal(100_00, await host.BalanceAsync(source));
    }

    // Taking the claim happens before OptimisticRetry, so there EF Core's strategy is the only layer.
    [Fact]
    public async Task Deadlock_while_taking_the_claim_is_retried_by_the_execution_strategy()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;

        faults.FailCommands(sql => sql.Contains(ClaimWrite, StringComparison.Ordinal), once: true, Deadlock);
        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());

        Assert.Equal(1, faults.Fired);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await AssertMovedOnceAsync(host, source, destination);
    }

    [Theory]
    [InlineData("MaxRetryCount", "0")]
    [InlineData("MaxRetryCount", "21")]
    [InlineData("MaxRetryDelay", "00:00:00")]
    [InlineData("MaxRetryDelay", "00:01:01")]
    public void Retry_settings_outside_their_range_stop_startup(string setting, string value)
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting($"Database:{setting}", value));

        var error = Assert.Throws<OptionsValidationException>(() => host.Services);

        Assert.Contains(setting, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_run_of_the_work_starts_with_an_empty_change_tracker()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var owner = await host.CreateUserAsync(UserRole.Customer);
        var tracked = new List<int>();

        faults.FailCommands(sql => sql.Contains("INSERT INTO [Accounts]", StringComparison.Ordinal), once: true, SqlFailures.Dropped);
        await scope.ServiceProvider.GetRequiredService<OptimisticRetry>().SaveAsync(
            "test",
            _ =>
            {
                tracked.Add(db.ChangeTracker.Entries().Count());
                db.Accounts.Add(Account.Open("Retried", Currency.From("EUR"), factory.Clock, ownerId: owner.Id));
                return Task.FromResult(true);
            },
            _ct);

        Assert.Equal([0, 0], tracked);
        Assert.Equal(1, await db.Accounts.CountAsync(a => a.OwnerId == owner.Id, _ct));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    [InlineData("Production")]
    public async Task Retrying_strategy_is_on_in_every_environment(string environment)
    {
        await using var host = factory.WithWebHostBuilder(b => b
            .UseEnvironment(environment)
            .UseSetting("Database:SeedDemoData", "false"));
        await using var scope = host.Services.CreateAsyncScope();

        var strategy = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>().Database.CreateExecutionStrategy();

        Assert.IsType<SqlServerRetryingExecutionStrategy>(strategy);
        Assert.True(strategy.RetriesOnFailure);
    }

    // EF Core adds 5 seconds to each wait for 40613, the error a paused database can answer with. On Azure a resume
    // arrived as a wait inside one open instead, which the connect timeout covers (ADR 0022).
    [Fact]
    public async Task Default_retries_wait_at_least_86_seconds_for_a_paused_database()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var defaults = new DatabaseOptions();
        var strategy = new RetryProbe(db.GetService<ExecutionStrategyDependencies>(), defaults.MaxRetryCount, defaults.MaxRetryDelay);

        var waits = strategy.WaitsFor(SqlFailures.Create(SqlFailures.DatabasePaused));

        Assert.Equal(defaults.MaxRetryCount, waits.Count);
        Assert.InRange(waits.Sum(w => w.TotalSeconds), 86, 95);
    }

    private static Exception Deadlock() => SqlFailures.Create(SqlFailures.Deadlock, severity: 13);

    private static async Task<(HttpClient Client, Guid Source, Guid Destination)> ArrangeAsync(WebApplicationFactory<Program> host)
    {
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var source = await host.CreateFundedAccountAsync(client, 100_00);
        var destination = await client.CreateAccountAsync("Savings");
        return (client, source.Id, destination.Id);
    }

    private static async Task AssertMovedOnceAsync(WebApplicationFactory<Program> host, Guid source, Guid destination)
    {
        Assert.Equal((90_00, 90_00, 2), await host.LedgerOfAsync(source));
        Assert.Equal((10_00, 10_00, 1), await host.LedgerOfAsync(destination));
        Assert.Single(await host.OutboxMessagesMentioningAsync(source));
    }

    // Without a retry count, the one from ApiFactory applies.
    private WebApplicationFactory<Program> WithFaults(FaultInjector faults, int? retries = null) =>
        factory.WithWebHostBuilder(b =>
        {
            if (retries is { } count)
            {
                b.UseSetting("Database:MaxRetryCount", count.ToString(CultureInfo.InvariantCulture));
            }

            b.ConfigureTestServices(services =>
                services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors)));
        });

    private sealed class RetryProbe(ExecutionStrategyDependencies dependencies, int maxRetryCount, TimeSpan maxRetryDelay)
        : SqlServerRetryingExecutionStrategy(dependencies, maxRetryCount, maxRetryDelay, errorNumbersToAdd: null)
    {
        public List<TimeSpan> WaitsFor(Exception exception)
        {
            var waits = new List<TimeSpan>();
            while (true)
            {
                ExceptionsEncountered.Add(exception);
                if (GetNextDelay(exception) is not { } wait)
                {
                    return waits;
                }

                waits.Add(wait);
            }
        }
    }
}