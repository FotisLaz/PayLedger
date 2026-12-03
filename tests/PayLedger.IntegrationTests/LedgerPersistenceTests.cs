using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests;

// These tests sit below the HTTP layer and use the DbContext from the API's container against real SQL Server.
[Collection(ApiCollection.Name)]
public class LedgerPersistenceTests(ApiFactory factory)
{
    private static readonly Currency Eur = Currency.From("EUR");
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrations_match_the_current_model()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);

        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(_ct));
    }

    [Fact]
    public async Task Database_has_read_committed_snapshot_enabled()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);

        var enabled = await db.Database
            .SqlQuery<bool>($"SELECT is_read_committed_snapshot_on AS [Value] FROM sys.databases WHERE database_id = DB_ID()")
            .SingleAsync(_ct);

        Assert.True(enabled);
    }

    [Fact]
    public async Task Database_allows_snapshot_isolation()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);

        var state = await db.Database
            .SqlQuery<byte>($"SELECT snapshot_isolation_state AS [Value] FROM sys.databases WHERE database_id = DB_ID()")
            .SingleAsync(_ct);

        Assert.Equal(1, state);
    }

    [Fact]
    public async Task Posted_transaction_round_trips_with_balances_and_entries()
    {
        var (treasuryId, aliceId) = await CreateFundedAccountAsync(1_000_00);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);
        var alice = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == aliceId, _ct);
        var aliceEntries = await db.LedgerEntries.Where(e => e.AccountId == aliceId).SumAsync(e => e.Amount, _ct);
        var transaction = await db.LedgerTransactions.AsNoTracking()
            .Include(t => t.Entries)
            .SingleAsync(t => t.Entries.Any(e => e.AccountId == aliceId), _ct);

        Assert.Equal(1_000_00, alice.Balance);
        Assert.Equal(Eur, alice.Currency);
        Assert.Equal(alice.Balance, aliceEntries);
        Assert.Equal(LedgerTransactionType.OpeningBalance, transaction.Type);
        Assert.Equal(2, transaction.Entries.Count);
        Assert.Equal(0, transaction.Entries.Sum(e => e.Amount));
        Assert.Contains(transaction.Entries, e => e.AccountId == treasuryId);
    }

    [Fact]
    public async Task Concurrent_update_of_the_same_account_throws_a_concurrency_exception()
    {
        var (treasuryId, aliceId) = await CreateFundedAccountAsync(1_000_00);

        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var secondScope = factory.Services.CreateAsyncScope();
        var first = Db(firstScope);
        var second = Db(secondScope);

        await PostOpeningBalanceAsync(first, treasuryId, aliceId, 10_00);
        await PostOpeningBalanceAsync(second, treasuryId, aliceId, 20_00);

        await first.SaveChangesAsync(_ct);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(_ct));
    }

    [Fact]
    public async Task Modifying_a_ledger_entry_is_rejected()
    {
        var (_, aliceId) = await CreateFundedAccountAsync(1_000_00);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);
        var entry = await db.LedgerEntries.FirstAsync(e => e.AccountId == aliceId, _ct);
        db.Entry(entry).Property(e => e.Amount).CurrentValue = 1;

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(_ct));
    }

    [Fact]
    public async Task Deleting_a_ledger_entry_is_rejected()
    {
        var (_, aliceId) = await CreateFundedAccountAsync(1_000_00);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);
        db.LedgerEntries.Remove(await db.LedgerEntries.FirstAsync(e => e.AccountId == aliceId, _ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(_ct));
    }

    [Fact]
    public async Task Database_rejects_a_balance_below_the_overdraft_limit()
    {
        var (_, aliceId) = await CreateFundedAccountAsync(1_00);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);

        await Assert.ThrowsAsync<SqlException>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE Accounts SET Balance = -1 WHERE Id = {aliceId}", _ct));
    }

    [Fact]
    public async Task Database_rejects_a_zero_ledger_entry()
    {
        var (_, aliceId) = await CreateFundedAccountAsync(1_00);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);
        var transactionId = await db.LedgerEntries.Where(e => e.AccountId == aliceId).Select(e => e.TransactionId).FirstAsync(_ct);

        await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlAsync(
            $"INSERT INTO LedgerEntries (Id, TransactionId, AccountId, Amount, Currency, CreatedAt) VALUES (NEWID(), {transactionId}, {aliceId}, 0, 'EUR', SYSUTCDATETIME())",
            _ct));
    }

    private static PayLedgerDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();

    private async Task<(Guid TreasuryId, Guid AccountId)> CreateFundedAccountAsync(long amount)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = Db(scope);
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var treasury = Account.Open("Treasury", Eur, time, overdraftLimit: long.MaxValue);
        var account = Account.Open("Alice", Eur, time);
        db.Accounts.AddRange(treasury, account);
        db.LedgerTransactions.Add(LedgerTransaction.Post(
            LedgerTransactionType.OpeningBalance,
            [new Posting(treasury, new Money(-amount, Eur)), new Posting(account, new Money(amount, Eur))],
            time));
        await db.SaveChangesAsync(_ct);

        return (treasury.Id, account.Id);
    }

    private async Task PostOpeningBalanceAsync(PayLedgerDbContext db, Guid treasuryId, Guid accountId, long amount)
    {
        var treasury = await db.Accounts.SingleAsync(a => a.Id == treasuryId, _ct);
        var account = await db.Accounts.SingleAsync(a => a.Id == accountId, _ct);
        db.LedgerTransactions.Add(LedgerTransaction.Post(
            LedgerTransactionType.OpeningBalance,
            [new Posting(treasury, new Money(-amount, Eur)), new Posting(account, new Money(amount, Eur))],
            TimeProvider.System));
    }
}