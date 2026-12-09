using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Core.Deposits;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

// Fills Deposits with finished history the way a long-running system would have it, so the recovery claim and the
// overdue count only stay cheap if they read the filtered index of Pending deposits.
public static class LargeDeposits
{
    public const int FinishedRows = 100_000;
    private const string SeedKeyPrefix = "seed-";

    // Runs once per database. The first seeded key marks it as done. Returns the account the pending rows go to.
    public static async Task<(Guid UserId, Guid AccountId)> SeedDepositsAsync(this WebApplicationFactory<Program> host)
    {
        var (client, user) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;
        var account = await client.CreateAccountAsync("Seeded deposits");

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var ct = TestContext.Current.CancellationToken;
        if (await db.Deposits.AnyAsync(d => d.IdempotencyKey == SeedKeyPrefix + "0", ct))
        {
            return (user.Id, account.Id);
        }

        var start = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(-3);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(2));
        await db.Database.ExecuteSqlAsync($$$"""
            INSERT INTO Deposits (Id, AccountId, RequestedBy, IdempotencyKey, Amount, Currency, Status, ProviderChargeId,
                FailureReason, LedgerTransactionId, CreatedAt, CompletedAt, NextCheckAt, RecoveryChecks)
            SELECT NEWID(), {{{account.Id}}}, {{{user.Id}}}, CONCAT({{{SeedKeyPrefix}}}, n.i), 1000, 'EUR',
                CASE WHEN n.i % 10 = 0 THEN 'Failed' ELSE 'Succeeded' END, CONCAT('ch_seed_', n.i),
                CASE WHEN n.i % 10 = 0 THEN 'card_declined' END, NULL, m.At, DATEADD(second, 2, m.At), m.At, 0
            FROM (SELECT TOP ({{{FinishedRows}}}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS i
                  FROM sys.all_objects AS a CROSS JOIN sys.all_objects AS b) AS n
            CROSS APPLY (SELECT DATEADD(second, n.i, {{{start}}}) AS At) AS m;
            """, ct);
        return (user.Id, account.Id);
    }

    // Pending deposits old enough for the worker, with no charge id, like ones whose POST got no answer.
    public static Task AddOldPendingAsync(this WebApplicationFactory<Program> host, Guid userId, Guid accountId, int count) =>
        host.AddOldDepositsAsync(userId, accountId, count, DepositStatus.Pending);

    // Ten minutes old unless an age is given, and without a charge id. Failed ones carry the reason the recovery
    // worker gives them.
    public static async Task AddOldDepositsAsync(
        this WebApplicationFactory<Program> host, Guid userId, Guid accountId, int count, DepositStatus status, TimeSpan? age = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var createdAt = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() - (age ?? TimeSpan.FromMinutes(10));
        var prefix = $"old-{Guid.NewGuid():N}-";
        var statusText = status.ToString();
        string? reason = status == DepositStatus.Failed ? Deposit.ChargeNotFoundReason : null;
        DateTimeOffset? completedAt = status == DepositStatus.Pending ? null : createdAt;
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(2));
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO Deposits (Id, AccountId, RequestedBy, IdempotencyKey, Amount, Currency, Status, FailureReason, CreatedAt, CompletedAt, NextCheckAt, RecoveryChecks)
            SELECT NEWID(), {accountId}, {userId}, CONCAT({prefix}, n.i), 1000, 'EUR', {statusText}, {reason}, {createdAt}, {completedAt}, {createdAt}, 0
            FROM (SELECT TOP ({count}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
                  FROM sys.all_objects AS a CROSS JOIN sys.all_objects AS b) AS n;
            """, TestContext.Current.CancellationToken);
    }
}