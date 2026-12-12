using System.Data;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Persistence.Configurations;

namespace PayLedger.Infrastructure.Outbox;

// Claims work for one dispatcher at a time. UPDLOCK plus READPAST lets several API instances claim at once: each one
// skips rows another is claiming instead of waiting for them or taking them too. Moving NextAttemptAt forward is the
// lease, so rows held by an instance that died become due again when it runs out.
//
// The claims have no ORDER BY on purpose. Sorting made the scan read and U-lock every due row before Top could stop
// it, and UPDLOCK holds those locks until the statement or transaction ends, so a second instance's READPAST skipped
// all of them and claimed nothing. Without the sort the scan stops after the batch. The dispatcher drains every due
// row in each run, so the order inside a run doesn't matter.
public sealed class OutboxStore(PayLedgerDbContext db, TimeProvider timeProvider)
{
    // The pending filters are spliced in as SQL text, not parameters, so the optimizer can match the filtered indexes.
    private const string ClaimMessagesSql =
        "WITH batch AS (SELECT TOP (@batchSize) * FROM [OutboxMessages] WITH (ROWLOCK, UPDLOCK, READPAST) WHERE "
        + OutboxMessageConfiguration.PendingFilter
        + " AND [NextAttemptAt] <= @now) "
        + "UPDATE batch SET [NextAttemptAt] = @leaseEnd, [LockToken] = @token OUTPUT inserted.[Id] AS [Value];";

    // The only place a delivery is claimed: it counts the attempt, moves NextAttemptAt to the end of the lease and
    // sets a new LockToken, which WebhookDelivery checks before an attempt can end.
    private const string ClaimDeliveriesSql =
        "WITH batch AS (SELECT TOP (@batchSize) * FROM [WebhookDeliveries] WITH (ROWLOCK, UPDLOCK, READPAST) WHERE "
        + WebhookDeliveryConfiguration.PendingFilter
        + " AND [NextAttemptAt] <= @now) "
        + "UPDATE batch SET [NextAttemptAt] = @leaseEnd, [LockToken] = @token, [Attempts] = [Attempts] + 1 OUTPUT inserted.[Id] AS [Value];";

    // Uses the same filter text as the claims, and both halves read only the filtered pending indexes. Under
    // READ_COMMITTED_SNAPSHOT it doesn't wait for rows being claimed.
    private const string CountPendingSql =
        "SELECT (SELECT COUNT_BIG(*) FROM [OutboxMessages] WHERE " + OutboxMessageConfiguration.PendingFilter + ") AS [Messages], "
        + "(SELECT COUNT_BIG(*) FROM [WebhookDeliveries] WHERE " + WebhookDeliveryConfiguration.PendingFilter + ") AS [Deliveries]";

    public Task<PendingCounts> CountPendingAsync(CancellationToken cancellationToken) =>
        db.Database.SqlQueryRaw<PendingCounts>(CountPendingSql).SingleAsync(cancellationToken);

    // Claims due messages and turns each into one delivery per active subscription, all in one transaction, so a
    // crash halfway leaves nothing behind and the message is simply claimed again. Returns how many it expanded. If the
    // connection drops after the commit, the second run finds those messages processed, so they are never expanded twice.
    public Task<int> ExpandAsync(int batchSize, TimeSpan lease, CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(ct => ExpandOnceAsync(batchSize, lease, ct), cancellationToken);

    private async Task<int> ExpandOnceAsync(int batchSize, TimeSpan lease, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var ids = await ClaimAsync(ClaimMessagesSql, batchSize, lease, Guid.NewGuid(), cancellationToken);
        if (ids.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return 0;
        }

        var messages = await db.OutboxMessages.Where(m => ids.Contains(m.Id)).ToListAsync(cancellationToken);
        var subscriptionIds = await db.WebhookSubscriptions
            .Where(s => s.IsActive)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        foreach (var message in messages)
        {
            foreach (var subscriptionId in subscriptionIds)
            {
                db.WebhookDeliveries.Add(WebhookDelivery.Create(message.Id, subscriptionId, timeProvider));
            }

            message.MarkProcessed(timeProvider);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return messages.Count;
    }

    // The claim commits on its own, so no transaction stays open while the deliveries are sent.
    public async Task<IReadOnlyList<ClaimedDelivery>> ClaimDeliveriesAsync(int batchSize, TimeSpan lease, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var token = Guid.NewGuid();

        var ids = await ClaimAsync(ClaimDeliveriesSql, batchSize, lease, token, cancellationToken);
        if (ids.Count == 0)
        {
            return [];
        }

        var claimed = await (
            from d in db.WebhookDeliveries
            join m in db.OutboxMessages on d.OutboxMessageId equals m.Id
            join s in db.WebhookSubscriptions on d.SubscriptionId equals s.Id
            where ids.Contains(d.Id) && d.LockToken == token
            orderby d.NextAttemptAt
            select new { Delivery = d, m.Type, m.Payload, m.TraceParent, s.Url, s.Secret, s.IsActive })
            .ToListAsync(cancellationToken);

        return [.. claimed.Select(c => new ClaimedDelivery(c.Delivery, c.Type, c.Payload, c.TraceParent, new Uri(c.Url), c.Secret, c.IsActive))];
    }

    // Saves the result of this one delivery's attempt. The other deliveries of the same claim share the DbContext, so
    // they must still be unchanged; their results are saved one at a time by their own calls. Returns false when the
    // lease ran out and another dispatcher claimed the delivery in the meantime; its result wins and this one is dropped.
    public async Task<bool> SaveAttemptAsync(WebhookDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        var entry = db.Entry(delivery);
        if (entry.State != EntityState.Modified
            || db.ChangeTracker.Entries().Any(e => e.Entity != delivery && e.State != EntityState.Unchanged))
        {
            throw new InvalidOperationException($"Only the attempt of delivery {delivery.Id} may be pending when it is saved.");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            entry.State = EntityState.Detached;
            return false;
        }
    }

    private async Task<List<Guid>> ClaimAsync(string sql, int batchSize, TimeSpan lease, Guid token, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return await db.Database
            .SqlQueryRaw<Guid>(
                sql,
                new SqlParameter("@batchSize", SqlDbType.Int) { Value = batchSize },
                new SqlParameter("@now", SqlDbType.DateTimeOffset) { Value = now },
                new SqlParameter("@leaseEnd", SqlDbType.DateTimeOffset) { Value = now + lease },
                new SqlParameter("@token", SqlDbType.UniqueIdentifier) { Value = token })
            .ToListAsync(cancellationToken);
    }
}