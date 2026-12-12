using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Idempotency;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Api.Concurrency;

public enum SaveStatus
{
    Saved,
    ClaimLost,
    Conflicted,
}

// Conflicts counts the attempts that hit a rowversion conflict or a deadlock and had to run again or give up.
public sealed record SaveResult<T>(SaveStatus Status, T? Value = default, int Conflicts = 0);

// Runs a unit of work and saves it in one database transaction. When a rowversion the work read has changed in the
// meantime, the work runs again from an empty change tracker, up to MaxAttempts times. The whole loop runs inside the
// database's execution strategy, so a dropped connection runs it again too.
//
// After a dropped connection nobody knows whether the commit went through. The work has to notice by itself that it
// already ran, such as by finding its idempotency record completed.
public sealed class OptimisticRetry(PayLedgerDbContext db, TimeProvider timeProvider, ILogger<OptimisticRetry> logger)
{
    public const int MaxAttempts = 5;

    // The final SaveChanges is the transaction.
    public Task<SaveResult<T>> SaveAsync<T>(string operation, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        RunAsync(operation, work, explicitTransaction: false, cancellationToken);

    // For work that saves some of its changes itself before the final save, such as claiming a unique key first.
    // Each attempt gets its own explicit transaction, so the early save and the final save commit or roll back together.
    public Task<SaveResult<T>> SaveInTransactionAsync<T>(
        string operation, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        RunAsync(operation, work, explicitTransaction: true, cancellationToken);

    private Task<SaveResult<T>> RunAsync<T>(
        string operation, Func<CancellationToken, Task<T>> work, bool explicitTransaction, CancellationToken cancellationToken)
    {
        // Counted outside the strategy, so a dropped connection doesn't give the work five new attempts: the two limits
        // add up instead of multiplying.
        var conflicts = 0;

        return db.Database.CreateExecutionStrategy().ExecuteAsync(
            async ct =>
            {
                while (true)
                {
                    db.ChangeTracker.Clear();

                    try
                    {
                        await using var transaction = explicitTransaction ? await db.Database.BeginTransactionAsync(ct) : null;
                        var value = await work(ct);
                        await db.SaveChangesAsync(ct);
                        if (transaction is not null)
                        {
                            await transaction.CommitAsync(ct);
                        }

                        return new SaveResult<T>(SaveStatus.Saved, value, conflicts);
                    }
                    catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity is IdempotencyRecord))
                    {
                        // Another request took over the idempotency claim. Running the work again can't win it back.
                        return new SaveResult<T>(SaveStatus.ClaimLost, Conflicts: conflicts);
                    }
                    catch (Exception ex) when (IsConflict(ex))
                    {
                        conflicts++;
                        if (conflicts >= MaxAttempts)
                        {
                            logger.LogWarning("{Operation} gave up after {MaxAttempts} concurrency conflicts", operation, MaxAttempts);
                            return new SaveResult<T>(SaveStatus.Conflicted, Conflicts: conflicts);
                        }

                        logger.LogInformation(
                            "Concurrency conflict on {Operation} attempt {Attempt} of {MaxAttempts}", operation, conflicts, MaxAttempts);
                        await Task.Delay(Backoff(conflicts), timeProvider, ct);
                    }
                }
            },
            cancellationToken);
    }

    // A deadlock victim's transaction has been rolled back by SQL Server, so it can run again like a rowversion
    // conflict. This is a safety net: the write order of each operation is what keeps deadlocks away.
    private static bool IsConflict(Exception ex) => ex is DbUpdateConcurrencyException || SqlErrors.IsDeadlock(ex);

    // Jitter spreads out retries from requests that collided, so they don't collide again on the next attempt.
    private static TimeSpan Backoff(int attempt) => TimeSpan.FromMilliseconds(Random.Shared.Next(10, 50) * attempt);
}