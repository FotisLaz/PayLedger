using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PayLedger.Api.Reconciliation;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Reconciliation;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// Every test works only on accounts it creates, and removes any bad rows it injects, so a failure in one
// test can't show up as a mismatch in another. Assertions are scoped to the test's own ids for the same reason.
[Collection(ReconciliationCollection.Name)]
public class ReconciliationTests(ApiFactory factory)
{
    private const string ReconciliationUrl = "/api/v1/reconciliation";
    private static readonly Currency Eur = Currency.From("EUR");
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reconciliation_of_a_consistent_ledger_reports_no_mismatches_for_my_accounts()
    {
        var (alice, source, destination) = await ArrangeAsync(factory);
        using var _ = alice;
        await TransferAsync(alice, source, destination, 25_00);
        using var admin = await AdminAsync(factory);

        var report = await ReconcileAsync(admin);

        await AssertCleanAsync(report, source, destination);
        Assert.True(report.AccountsChecked >= 2);
        Assert.True(report.TransactionsChecked >= 2);
    }

    [Fact]
    public async Task Customer_cannot_run_reconciliation()
    {
        var (customer, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = customer;

        var response = await customer.GetAsync(ReconciliationUrl, _ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Reconciliation_reports_an_account_whose_balance_does_not_match_its_entries()
    {
        var (alice, source, _) = await ArrangeAsync(factory);
        using var _ = alice;
        using var admin = await AdminAsync(factory);

        await ExecuteSqlAsync(db => db.Database.ExecuteSqlAsync($"UPDATE Accounts SET Balance = Balance + 1 WHERE Id = {source}", _ct));
        try
        {
            var report = await ReconcileAsync(admin);

            var mismatch = Assert.Single(report.AccountMismatches, m => m.AccountId == source);
            Assert.Equal(new AccountMismatch(source, "EUR", 100_01, 100_00), mismatch);
            Assert.Equal(1, mismatch.Difference);
            Assert.False(report.IsBalanced);
        }
        finally
        {
            await ExecuteSqlAsync(db => db.Database.ExecuteSqlAsync($"UPDATE Accounts SET Balance = Balance - 1 WHERE Id = {source}", _ct));
        }
    }

    [Fact]
    public async Task Reconciliation_reports_a_transaction_whose_entries_do_not_sum_to_zero()
    {
        var (alice, source, destination) = await ArrangeAsync(factory);
        using var _ = alice;
        using var admin = await AdminAsync(factory);
        var transactionId = Guid.NewGuid();
        var now = factory.Clock.GetUtcNow();

        await ExecuteSqlAsync(db => db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO LedgerTransactions (Id, Type, CreatedAt) VALUES ({transactionId}, 'Transfer', {now});
            INSERT INTO LedgerEntries (Id, TransactionId, AccountId, Amount, Currency, CreatedAt) VALUES
                ({Guid.NewGuid()}, {transactionId}, {source}, -500, 'EUR', {now}),
                ({Guid.NewGuid()}, {transactionId}, {destination}, 400, 'EUR', {now});
            """,
            _ct));
        try
        {
            var report = await ReconcileAsync(admin);

            Assert.Contains(new UnbalancedTransaction(transactionId, LedgerTransactionType.Transfer, 2, -100), report.UnbalancedTransactions);
            Assert.Contains(report.AccountMismatches, m => m.AccountId == source);
            Assert.Contains(report.AccountMismatches, m => m.AccountId == destination);
        }
        finally
        {
            await DeleteTransactionAsync(transactionId);
        }
    }

    [Fact]
    public async Task Reconciliation_reports_a_transaction_without_entries()
    {
        using var admin = await AdminAsync(factory);
        var transactionId = Guid.NewGuid();
        var now = factory.Clock.GetUtcNow();

        await ExecuteSqlAsync(db => db.Database.ExecuteSqlAsync(
            $"INSERT INTO LedgerTransactions (Id, Type, CreatedAt) VALUES ({transactionId}, 'Deposit', {now})", _ct));
        try
        {
            var report = await ReconcileAsync(admin);

            Assert.Contains(new UnbalancedTransaction(transactionId, LedgerTransactionType.Deposit, 0, 0), report.UnbalancedTransactions);
        }
        finally
        {
            await DeleteTransactionAsync(transactionId);
        }
    }

    [Fact]
    public async Task Reconciliation_does_not_wait_for_or_report_an_uncommitted_transfer()
    {
        var (alice, source, destination) = await ArrangeAsync(factory);
        using var _ = alice;
        using var admin = await AdminAsync(factory);
        var transactionsBefore = await TransactionCountAsync();

        await using var held = await HoldTransferAsync(factory, source, destination, 10_00);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        var report = await (await admin.GetAsync(ReconciliationUrl, timeout.Token)).Content
            .ReadFromJsonAsync<ReconciliationReport>(TestJson.Options, timeout.Token);

        await AssertCleanAsync(report!, source, destination);
        Assert.Equal(transactionsBefore, report!.TransactionsChecked);
    }

    [Fact]
    public async Task Reconciliation_sees_one_snapshot_when_a_transfer_commits_between_its_queries()
    {
        var hook = new CommandHook();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(hook))));
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;
        using var admin = await AdminAsync(host);
        var transactionsBefore = await TransactionCountAsync();

        // The held transfer runs on the base factory, so the hook on the test host only sees the reconciler's commands.
        await using var held = await HoldTransferAsync(factory, source, destination, 10_00);
        hook.Arm(
            sql => sql.Contains("COUNT(*)", StringComparison.Ordinal) && sql.Contains("FROM [Accounts]", StringComparison.Ordinal),
            () => held.CommitAsync(_ct));

        var during = await ReconcileAsync(admin);
        var after = await ReconcileAsync(admin);

        Assert.True(held.Committed);
        await AssertCleanAsync(during, source, destination);
        Assert.Equal(transactionsBefore, during.TransactionsChecked);
        await AssertCleanAsync(after, source, destination);
        Assert.Equal(transactionsBefore + 1, after.TransactionsChecked);
        Assert.Equal(90_00, await factory.BalanceAsync(source));
    }

    [Fact]
    public async Task Reconciliation_during_parallel_transfers_never_reports_a_mismatch()
    {
        var (alice, source, destination) = await ArrangeAsync(factory);
        using var _ = alice;
        using var admin = await AdminAsync(factory);

        var transfers = Enumerable.Range(0, 20).Select(i => alice.TransferAsync(
            TransfersApiTests.Body(source, destination, 1_00), TestLedger.NewKey())).ToList();
        var reconciliations = Enumerable.Range(0, 10).Select(i => ReconcileAsync(admin)).ToList();

        var reports = await Task.WhenAll(reconciliations);
        await Task.WhenAll(transfers);

        foreach (var report in reports)
        {
            await AssertCleanAsync(report, source, destination);
        }

        await AssertCleanAsync(await ReconcileAsync(admin), source, destination);
    }

    [Fact]
    public async Task Reconciliation_job_logs_an_error_when_it_finds_a_mismatch()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = WithLogs(factory, logs);
        var (alice, source, _) = await ArrangeAsync(host);
        using var _ = alice;

        await ExecuteSqlAsync(db => db.Database.ExecuteSqlAsync($"UPDATE Accounts SET Balance = Balance + 1 WHERE Id = {source}", _ct));
        try
        {
            var report = await host.Services.GetRequiredService<ReconciliationJob>().RunOnceAsync(_ct);

            Assert.NotNull(report);
            Assert.Contains(report.AccountMismatches, m => m.AccountId == source);
            Assert.Contains(
                logs.For<ReconciliationJob>(),
                l => l.Level == LogLevel.Error && l.Message.Contains(source.ToString(), StringComparison.Ordinal));
        }
        finally
        {
            await ExecuteSqlAsync(db => db.Database.ExecuteSqlAsync($"UPDATE Accounts SET Balance = Balance - 1 WHERE Id = {source}", _ct));
        }
    }

    [Fact]
    public async Task Reconciliation_job_survives_a_database_failure_and_runs_again_next_time()
    {
        var logs = new CapturingLoggerProvider();
        var faults = new FaultInjector();
        await using var host = WithLogs(factory, logs, faults);
        var job = host.Services.GetRequiredService<ReconciliationJob>();

        faults.FailCommands(sql => sql.Contains("FROM [LedgerTransactions]", StringComparison.Ordinal));
        var failed = await job.RunOnceAsync(_ct);
        faults.Clear();
        var recovered = await job.RunOnceAsync(_ct);

        Assert.Null(failed);
        Assert.Contains(logs.For<ReconciliationJob>(), l => l.Level == LogLevel.Error && l.Exception is SimulatedDatabaseFailure);
        Assert.NotNull(recovered);
    }

    [Fact]
    public async Task Reconciliation_run_with_the_database_unreachable_logs_an_error_without_sql_server_text()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(b => b
            .UseUnreachableDatabase()
            .ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));

        var failed = await host.Services.GetRequiredService<ReconciliationJob>().RunOnceAsync(_ct);

        Assert.Null(failed);
        var error = Assert.Single(logs.For<ReconciliationJob>(), l => l.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Null(error.Exception);
        Assert.Contains("SqlException", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reconciliation_run_cancelled_by_shutdown_is_not_logged_as_an_error()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = WithLogs(factory, logs);
        var job = host.Services.GetRequiredService<ReconciliationJob>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job.RunOnceAsync(new CancellationToken(canceled: true)));

        Assert.DoesNotContain(logs.For<ReconciliationJob>(), l => l.Level >= LogLevel.Error);
    }

    // Checks only the test's own accounts and the transactions that touch them.
    private async Task AssertCleanAsync(ReconciliationReport report, params Guid[] accountIds)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var transactionIds = await scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>().LedgerEntries
            .Where(e => accountIds.Contains(e.AccountId))
            .Select(e => e.TransactionId)
            .Distinct()
            .ToListAsync(_ct);

        Assert.DoesNotContain(report.AccountMismatches, m => accountIds.Contains(m.AccountId));
        Assert.DoesNotContain(report.UnbalancedTransactions, t => transactionIds.Contains(t.TransactionId));
    }

    private static WebApplicationFactory<Program> WithLogs(
        WebApplicationFactory<Program> factory, CapturingLoggerProvider logs, FaultInjector? faults = null) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(logs);
            if (faults is not null)
            {
                services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors));
            }
        }));

    private static async Task<(HttpClient Client, Guid Source, Guid Destination)> ArrangeAsync(WebApplicationFactory<Program> host)
    {
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var source = await host.CreateFundedAccountAsync(client, 100_00);
        var destination = await client.CreateAccountAsync("Savings");
        return (client, source.Id, destination.Id);
    }

    private static async Task<HttpClient> AdminAsync(WebApplicationFactory<Program> host) =>
        (await host.CreateAuthenticatedClientAsync(UserRole.Admin)).Client;

    private static async Task TransferAsync(HttpClient client, Guid source, Guid destination, long amount)
    {
        var response = await client.TransferAsync(TransfersApiTests.Body(source, destination, amount), TestLedger.NewKey());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<ReconciliationReport> ReconcileAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<ReconciliationReport>(ReconciliationUrl, TestJson.Options, _ct))!;

    private async Task ExecuteSqlAsync(Func<PayLedgerDbContext, Task<int>> sql)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await sql(scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>());
    }

    private Task DeleteTransactionAsync(Guid transactionId) => ExecuteSqlAsync(db => db.Database.ExecuteSqlAsync(
        $"""
        DELETE FROM LedgerEntries WHERE TransactionId = {transactionId};
        DELETE FROM LedgerTransactions WHERE Id = {transactionId};
        """,
        _ct));

    private async Task<int> TransactionCountAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>().LedgerTransactions.CountAsync(_ct);
    }

    // Posts a transfer inside a database transaction and keeps it open, the way a transfer looks while it's in flight.
    private static async Task<HeldTransfer> HoldTransferAsync(
        WebApplicationFactory<Program> host, Guid sourceId, Guid destinationId, long amount)
    {
        var ct = TestContext.Current.CancellationToken;
        var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var (transaction, _) = await db.HoldAsync(async () =>
        {
            var source = await db.Accounts.SingleAsync(a => a.Id == sourceId, ct);
            var destination = await db.Accounts.SingleAsync(a => a.Id == destinationId, ct);
            db.LedgerTransactions.Add(Transfer.Post(source, destination, new Money(amount, Eur), time));
            return await db.SaveChangesAsync(ct);
        });

        return new HeldTransfer(scope, transaction);
    }

    private sealed class HeldTransfer(AsyncServiceScope scope, IDbContextTransaction transaction)
        : IAsyncDisposable
    {
        public bool Committed { get; private set; }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await transaction.CommitAsync(cancellationToken);
            Committed = true;
        }

        // Disposing an uncommitted transaction rolls it back.
        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await scope.DisposeAsync();
        }
    }
}