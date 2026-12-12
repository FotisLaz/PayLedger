using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

public static class HeldTransactions
{
    // Runs the work in a transaction and leaves it open, the way another request looks while it is still running. A
    // retrying execution strategy only allows transactions that start inside it, so the work runs through it too.
    public static Task<(IDbContextTransaction Transaction, T Result)> HoldAsync<T>(this PayLedgerDbContext db, Func<Task<T>> work) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var transaction = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            return (transaction, await work());
        });
}