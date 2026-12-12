using System.Data;

using Microsoft.EntityFrameworkCore;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.Reconciliation;

public sealed class LedgerReconciler(PayLedgerDbContext db, TimeProvider timeProvider)
{
    public const int MaxReported = 100;

    // Every query runs in one SNAPSHOT transaction, so the counts and both lists describe the same committed state.
    // A transfer that is in flight, or commits halfway through the run, is either fully in that state or fully out of it.
    public Task<ReconciliationReport> RunAsync(CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(RunOnceAsync, cancellationToken);

    private async Task<ReconciliationReport> RunOnceAsync(CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var checkedAt = timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Snapshot, cancellationToken);

        var accountsChecked = await db.Accounts.CountAsync(cancellationToken);
        var transactionsChecked = await db.LedgerTransactions.CountAsync(cancellationToken);

        var accountMismatches = db.Accounts.AsNoTracking()
            .Select(a => new
            {
                a.Id,
                a.Currency,
                a.Balance,
                EntriesTotal = db.LedgerEntries.Where(e => e.AccountId == a.Id).Sum(e => (long?)e.Amount) ?? 0,
            })
            .Where(a => a.Balance != a.EntriesTotal);

        var unbalancedTransactions = db.LedgerTransactions.AsNoTracking()
            .Select(t => new
            {
                t.Id,
                t.Type,
                EntryCount = db.LedgerEntries.Count(e => e.TransactionId == t.Id),
                EntriesTotal = db.LedgerEntries.Where(e => e.TransactionId == t.Id).Sum(e => (long?)e.Amount) ?? 0,
            })
            .Where(t => t.EntriesTotal != 0 || t.EntryCount < 2);

        var accountMismatchCount = await accountMismatches.CountAsync(cancellationToken);
        var accountRows = await accountMismatches
            .OrderBy(a => a.Id)
            .Take(MaxReported)
            .Select(a => new AccountMismatch(a.Id, a.Currency.Code, a.Balance, a.EntriesTotal))
            .ToListAsync(cancellationToken);

        var unbalancedCount = await unbalancedTransactions.CountAsync(cancellationToken);
        var transactionRows = await unbalancedTransactions
            .OrderBy(t => t.Id)
            .Take(MaxReported)
            .Select(t => new UnbalancedTransaction(t.Id, t.Type, t.EntryCount, t.EntriesTotal))
            .ToListAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new ReconciliationReport(
            checkedAt, accountsChecked, transactionsChecked, accountMismatchCount, accountRows, unbalancedCount, transactionRows);
    }
}