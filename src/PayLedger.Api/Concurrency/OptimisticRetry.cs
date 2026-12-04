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

public sealed record SaveResult<T>(SaveStatus Status, T? Value = default);

// Runs a unit of work and saves it with one SaveChanges, which is one database transaction. When a rowversion the
// work read has changed in the meantime, the work runs again from an empty change tracker, up to MaxAttempts times.
public sealed class OptimisticRetry(PayLedgerDbContext db, TimeProvider timeProvider, ILogger<OptimisticRetry> logger)
{
    public const int MaxAttempts = 5;

    public async Task<SaveResult<T>> SaveAsync<T>(string operation, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            var value = await work(cancellationToken);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new SaveResult<T>(SaveStatus.Saved, value);
            }
            catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity is IdempotencyRecord))
            {
                // Another request took over the idempotency claim. Running the work again can't win it back.
                return new SaveResult<T>(SaveStatus.ClaimLost);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                logger.LogInformation("Concurrency conflict on {Operation} attempt {Attempt} of {MaxAttempts}", operation, attempt, MaxAttempts);
                await Task.Delay(Backoff(attempt), timeProvider, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogWarning("{Operation} gave up after {MaxAttempts} concurrency conflicts", operation, MaxAttempts);
                return new SaveResult<T>(SaveStatus.Conflicted);
            }
        }
    }

    // Jitter spreads out retries from requests that collided, so they don't collide again on the next attempt.
    private static TimeSpan Backoff(int attempt) => TimeSpan.FromMilliseconds(Random.Shared.Next(10, 50) * attempt);
}