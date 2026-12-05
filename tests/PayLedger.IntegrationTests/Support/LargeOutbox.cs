using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

// Fills the outbox with finished history the way a long-running system would have it: processed messages and
// delivered deliveries, older than anything a test adds, so new pending rows sit at the end of the clustered order.
public static class LargeOutbox
{
    public const int FinishedRows = 100_000;

    private static readonly Guid SeedSubscriptionId = new("5eed0000-0000-0000-0000-000000000001");

    // Runs once per database. The seed's inactive subscription marks it as done.
    public static async Task SeedAsync(this WebApplicationFactory<Program> host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var ct = TestContext.Current.CancellationToken;
        if (await db.WebhookSubscriptions.AnyAsync(s => s.Id == SeedSubscriptionId, ct))
        {
            return;
        }

        var start = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(-3);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(2));

        // The payload has the size and shape of a transfer.completed envelope, so the pages hold as many rows as in production.
        await db.Database.ExecuteSqlAsync($$$"""
            INSERT INTO WebhookSubscriptions (Id, Url, Secret, IsActive, CreatedAt, DeactivatedAt)
            VALUES ({{{SeedSubscriptionId}}}, N'https://seed.example.com/hooks', 'seed-secret', 0, {{{start}}}, {{{start}}});

            INSERT INTO OutboxMessages (Id, Type, Payload, CreatedAt, NextAttemptAt, LockToken, ProcessedAt, TraceParent)
            SELECT m.Id, 'transfer.completed',
                CONCAT(N'{"id":"', m.Id, N'","type":"transfer.completed","createdAt":"', CONVERT(nvarchar(40), m.At, 127),
                       N'","data":{"id":"', NEWID(), N'","sourceAccountId":"', NEWID(), N'","destinationAccountId":"', NEWID(),
                       N'","amountMinor":100,"currency":"EUR","createdAt":"', CONVERT(nvarchar(40), m.At, 127), N'"}}'),
                m.At, m.At, NULL, DATEADD(millisecond, 500, m.At),
                CONCAT('00-', REPLACE(CONVERT(char(36), NEWID()), '-', ''), '-', LEFT(REPLACE(CONVERT(char(36), NEWID()), '-', ''), 16), '-01')
            FROM (SELECT TOP ({{{FinishedRows}}}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS i
                  FROM sys.all_objects AS a CROSS JOIN sys.all_objects AS b) AS n
            CROSS APPLY (SELECT NEWID() AS Id, DATEADD(second, n.i, {{{start}}}) AS At) AS m;

            INSERT INTO WebhookDeliveries (Id, OutboxMessageId, SubscriptionId, Status, Attempts, NextAttemptAt, LockToken, LastError, CreatedAt, CompletedAt)
            SELECT NEWID(), m.Id, {{{SeedSubscriptionId}}}, 'Delivered', 1, DATEADD(millisecond, 500, m.CreatedAt), NULL, NULL,
                DATEADD(millisecond, 500, m.CreatedAt), DATEADD(second, 1, m.CreatedAt)
            FROM OutboxMessages AS m
            WHERE m.CreatedAt >= {{{start}}} AND m.CreatedAt < {{{start.AddSeconds(FinishedRows)}}};
            """, ct);
    }
}