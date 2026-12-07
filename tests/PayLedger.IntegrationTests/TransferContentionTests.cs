using System.Net;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// Transfers that touch the same accounts at the same time (ADR 0013). Tests in a collection run one at a time
// against their own SQL Server, so the server-wide deadlock counter only sees these transfers.
[Collection(ApiCollection.Name)]
public class TransferContentionTests(ApiFactory factory)
{
    private const string Conflicts = "transfer_conflicts_total";
    private const int MaxClientRetries = 20;
    private static readonly TimeSpan BlockedTimeout = TimeSpan.FromSeconds(10);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Transfer_waits_for_an_uncommitted_write_to_its_account_and_then_succeeds_without_a_conflict()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var metrics = new MetricCapture(host.Services);
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var __ = client;
        var source = await host.CreateFundedAccountAsync(client, 10_00);
        var destination = await client.CreateAccountAsync("Savings");

        // Another writer has changed the source account's rowversion and hasn't committed yet.
        await using var writer = await OpenAsync(host.Services);
        await using var writerTransaction = (SqlTransaction)await writer.BeginTransactionAsync(_ct);
        var writerSession = await SessionIdAsync(writer, writerTransaction);
        await ExecuteAsync(writer, writerTransaction, "UPDATE [Accounts] SET [Balance] = [Balance] WHERE [Id] = @id", source.Id);

        var transfer = client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), TestLedger.NewKey());
        var blocked = await WaitForRequestBlockedByAsync(host.Services, writerSession);

        // The transfer waits on its read of the accounts, before its own transaction starts, so it holds no lock the
        // writer could ever need.
        Assert.StartsWith("SELECT", blocked.Statement.TrimStart(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, blocked.OpenTransactions);
        Assert.Equal(0, blocked.ExclusiveLocks);

        await writerTransaction.CommitAsync(_ct);
        var response = await transfer;

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(0, metrics.Sum(Conflicts));
        Assert.Equal(9_00, await host.BalanceAsync(source.Id));
    }

    [Fact]
    public async Task Parallel_transfers_in_both_directions_between_two_accounts_keep_the_ledger_balanced()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;
        var a = await factory.CreateFundedAccountAsync(client, 1_000_00);
        var b = await factory.CreateFundedAccountAsync(client, 1_000_00);
        var deadlocksBefore = await DeadlockCountAsync();

        // 25 transfers of 1.00 from A to B and 25 of 2.00 from B to A, all at once.
        var statuses = await Task.WhenAll(Enumerable.Range(0, 50).Select(i => i % 2 == 0
            ? TransferRetryingConflictsAsync(client, TransfersApiTests.Body(a.Id, b.Id, 1_00))
            : TransferRetryingConflictsAsync(client, TransfersApiTests.Body(b.Id, a.Id, 2_00))));

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.Created, s));
        Assert.Equal(deadlocksBefore, await DeadlockCountAsync());
        Assert.Equal(1_025_00, await factory.BalanceAsync(a.Id));
        Assert.Equal(975_00, await factory.BalanceAsync(b.Id));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        Guid[] ids = [a.Id, b.Id];
        var entryTotals = await db.LedgerEntries
            .Where(e => ids.Contains(e.AccountId))
            .GroupBy(e => e.AccountId)
            .Select(g => new { AccountId = g.Key, Total = g.Sum(e => e.Amount) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Total, _ct);
        var transactionIds = await db.LedgerEntries.Where(e => ids.Contains(e.AccountId)).Select(e => e.TransactionId).Distinct().ToListAsync(_ct);
        var unbalanced = await db.LedgerEntries
            .Where(e => transactionIds.Contains(e.TransactionId))
            .GroupBy(e => e.TransactionId)
            .CountAsync(g => g.Sum(e => e.Amount) != 0, _ct);

        Assert.Equal(1_025_00, entryTotals[a.Id]);
        Assert.Equal(975_00, entryTotals[b.Id]);
        Assert.Equal(52, transactionIds.Count);
        Assert.Equal(0, unbalanced);
    }

    private sealed record BlockedRequest(string Statement, int OpenTransactions, int ExclusiveLocks);

    private async Task<SqlConnection> OpenAsync(IServiceProvider services)
    {
        var connection = new SqlConnection(services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString);
        await connection.OpenAsync(_ct);
        return connection;
    }

    private async Task<short> SessionIdAsync(SqlConnection connection, SqlTransaction transaction)
    {
        await using var command = new SqlCommand("SELECT CAST(@@SPID AS smallint)", connection, transaction);
        return (short)(await command.ExecuteScalarAsync(_ct))!;
    }

    private async Task ExecuteAsync(SqlConnection connection, SqlTransaction transaction, string sql, Guid id)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@id", id);
        await command.ExecuteNonQueryAsync(_ct);
    }

    // The request that waits on the writer's session, with what it runs, its session's open transactions and the
    // exclusive locks that session holds.
    private async Task<BlockedRequest> WaitForRequestBlockedByAsync(IServiceProvider services, short writerSession)
    {
        const string sql = """
            SELECT SUBSTRING(t.text, r.statement_start_offset / 2 + 1, 200),
                   s.open_transaction_count,
                   (SELECT COUNT(*) FROM sys.dm_tran_locks l
                    WHERE l.request_session_id = r.session_id AND l.request_mode = 'X' AND l.request_status = 'GRANT')
            FROM sys.dm_exec_requests r
            JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id
            CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) t
            WHERE r.blocking_session_id = @writer
            """;

        await using var monitor = await OpenAsync(services);
        var deadline = DateTime.UtcNow + BlockedTimeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var command = new SqlCommand(sql, monitor);
            command.Parameters.AddWithValue("@writer", writerSession);
            await using var reader = await command.ExecuteReaderAsync(_ct);
            if (await reader.ReadAsync(_ct))
            {
                return new BlockedRequest(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2));
            }

            await Task.Delay(20, _ct);
        }

        Assert.Fail($"No request was blocked by session {writerSession} within {BlockedTimeout}.");
        return null!;
    }

    private async Task<long> DeadlockCountAsync()
    {
        await using var connection = await OpenAsync(factory.Services);
        await using var command = new SqlCommand(
            "SELECT cntr_value FROM sys.dm_os_performance_counters WHERE counter_name LIKE 'Number of Deadlocks/sec%' AND instance_name = '_Total'",
            connection);
        return (long)(await command.ExecuteScalarAsync(_ct))!;
    }

    // A well-behaved client retries a 409 with the same key. The cap makes a bug fail the test instead of hanging it.
    private async Task<HttpStatusCode> TransferRetryingConflictsAsync(HttpClient client, object body)
    {
        var key = TestLedger.NewKey();
        for (var attempt = 0; attempt <= MaxClientRetries; attempt++)
        {
            var response = await client.TransferAsync(body, key);
            if (response.StatusCode != HttpStatusCode.Conflict)
            {
                return response.StatusCode;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 50)), _ct);
        }

        Assert.Fail($"Transfer with key {key} still returned 409 after {MaxClientRetries} retries.");
        return HttpStatusCode.Conflict;
    }
}