using System.Net;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Deposits;
using PayLedger.Core.Deposits;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

public static class TestRecovery
{
    // The defaults of DepositRecoveryOptions, which ApiFactory keeps.
    public static readonly TimeSpan MinAge = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan NotFoundGrace = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(3);

    public static async Task<RecoveryReport> RecoverAsync(this WebApplicationFactory<Program> host) =>
        await host.Services.GetRequiredService<DepositRecoveryWorker>().RunOnceAsync(TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("The recovery run failed.");

    // A deposit the provider never answered: the POST got 503 three times, so the deposit has no charge id.
    public static async Task<Deposit> CreateUnchargedDepositAsync(
        this WebApplicationFactory<Program> host, HttpClient client, Guid userId, Guid accountId, long amount)
    {
        var key = TestLedger.NewKey();
        var response = await client.DepositAsync(TestDeposits.Body(accountId, amount), key);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var deposit = Assert.Single(await host.DepositsForKeyAsync(userId, key));
        Assert.Null(deposit.ProviderChargeId);
        return deposit;
    }

    public static async Task<Deposit> DepositAsync(this WebApplicationFactory<Program> host, Guid depositId) =>
        await host.FindDepositAsync(depositId) ?? throw new InvalidOperationException($"Deposit {depositId} is gone.");

    // Balance, the sum of the account's entries, and how many entries it has.
    public static async Task<(long Balance, long EntrySum, int Entries)> LedgerOfAsync(this WebApplicationFactory<Program> host, Guid accountId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var ct = TestContext.Current.CancellationToken;
        var balance = await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Balance).SingleAsync(ct);
        var entries = await db.LedgerEntries.AsNoTracking().Where(e => e.AccountId == accountId).Select(e => e.Amount).ToListAsync(ct);
        return (balance, entries.Sum(), entries.Count);
    }

    // Every ledger transaction behind a deposit sums to zero.
    public static async Task<long> TransactionSumAsync(this WebApplicationFactory<Program> host, Guid transactionId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.LedgerEntries.AsNoTracking()
            .Where(e => e.TransactionId == transactionId)
            .SumAsync(e => e.Amount, TestContext.Current.CancellationToken);
    }

    // Counted with LINQ rather than the store's SQL, so deposits_pending_overdue is checked against a second query.
    public static async Task<List<Guid>> OverdueDepositIdsAsync(this WebApplicationFactory<Program> host, DateTimeOffset cutoff)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.Deposits.AsNoTracking()
            .Where(d => d.Status == DepositStatus.Pending && d.CreatedAt <= cutoff)
            .Select(d => d.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
    }
}