using System.Data;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Persistence.Configurations;

namespace PayLedger.Infrastructure.Deposits;

// Claims old Pending deposits for one recovery worker at a time, the same way OutboxStore claims deliveries:
// UPDLOCK plus READPAST lets several instances claim at once, and moving NextCheckAt to the end of the lease keeps
// the rows away from other workers until it runs out. No ORDER BY, for the reason in OutboxStore.
public sealed class DepositRecoveryStore(PayLedgerDbContext db, TimeProvider timeProvider)
{
    // The pending filter is spliced in as SQL text, not a parameter, so the optimizer can match the filtered index.
    private const string ClaimSql =
        "WITH batch AS (SELECT TOP (@batchSize) * FROM [Deposits] WITH (ROWLOCK, UPDLOCK, READPAST) WHERE "
        + DepositConfiguration.PendingFilter
        + " AND [NextCheckAt] <= @now AND [CreatedAt] <= @olderThan) "
        + "UPDATE batch SET [NextCheckAt] = @leaseEnd, [RecoveryChecks] = [RecoveryChecks] + 1 OUTPUT inserted.[Id] AS [Value];";

    private const string CountOverdueSql =
        "SELECT COUNT_BIG(*) AS [Value] FROM [Deposits] WHERE " + DepositConfiguration.PendingFilter + " AND [CreatedAt] <= @olderThan";

    // The claim commits on its own, so no transaction stays open while the provider is asked.
    public async Task<IReadOnlyList<Guid>> ClaimAsync(int batchSize, TimeSpan minAge, TimeSpan lease, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return await db.Database
            .SqlQueryRaw<Guid>(
                ClaimSql,
                new SqlParameter("@batchSize", SqlDbType.Int) { Value = batchSize },
                new SqlParameter("@now", SqlDbType.DateTimeOffset) { Value = now },
                new SqlParameter("@olderThan", SqlDbType.DateTimeOffset) { Value = now - minAge },
                new SqlParameter("@leaseEnd", SqlDbType.DateTimeOffset) { Value = now + lease })
            .ToListAsync(cancellationToken);
    }

    // Pending deposits older than minAge, claimed or not. Reads only the filtered index.
    public Task<long> CountOverdueAsync(TimeSpan minAge, CancellationToken cancellationToken) =>
        db.Database
            .SqlQueryRaw<long>(
                CountOverdueSql,
                new SqlParameter("@olderThan", SqlDbType.DateTimeOffset) { Value = timeProvider.GetUtcNow() - minAge })
            .SingleAsync(cancellationToken);
}