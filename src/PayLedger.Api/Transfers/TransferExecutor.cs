using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Idempotency;
using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Idempotency;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Api.Transfers;

public sealed class TransferExecutor(
    PayLedgerDbContext db,
    IdempotencyStore idempotency,
    TimeProvider timeProvider,
    ILogger<TransferExecutor> logger)
{
    public const int MaxAttempts = 5;

    // Returns null when the accounts stayed busy for every attempt or the claim was taken over; the client should retry with the same key.
    // Entries, balances and the completed idempotency record are written by one SaveChanges, which is one database transaction.
    public async Task<StoredResponse?> TryExecuteAsync(
        TransferCommand command, IdempotencyRecord claim, Func<TransferOutcome, StoredResponse> render, CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                db.ChangeTracker.Clear();

                var record = await FindClaimAsync(claim, cancellationToken);
                if (record is null)
                {
                    logger.LogWarning("Idempotency claim {Key} was taken over before the transfer ran", claim.Key);
                    return null;
                }

                var outcome = await PostAsync(command, cancellationToken);
                record.Complete(render(outcome), timeProvider);

                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                    return record.Response;
                }
                catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity is IdempotencyRecord))
                {
                    logger.LogWarning("Idempotency claim {Key} was taken over while the transfer ran", claim.Key);
                    return null;
                }
                catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
                {
                    logger.LogInformation("Concurrency conflict on transfer attempt {Attempt} of {MaxAttempts}", attempt, MaxAttempts);
                    await Task.Delay(Backoff(attempt), timeProvider, cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    logger.LogWarning("Transfer gave up after {MaxAttempts} concurrency conflicts", MaxAttempts);
                    await ReleaseAsync(claim);
                    return null;
                }
            }
        }
        catch (Exception)
        {
            // If the commit went through before the failure, the record is completed and the release does nothing.
            await ReleaseAsync(claim);
            throw;
        }
    }

    // Jitter spreads out retries from requests that collided, so they don't collide again on the next attempt.
    private static TimeSpan Backoff(int attempt) => TimeSpan.FromMilliseconds(Random.Shared.Next(10, 50) * attempt);

    private Task<IdempotencyRecord?> FindClaimAsync(IdempotencyRecord claim, CancellationToken cancellationToken) =>
        db.IdempotencyRecords.SingleOrDefaultAsync(
            r => r.UserId == claim.UserId
                && r.Key == claim.Key
                && r.ClaimToken == claim.ClaimToken
                && r.Status == IdempotencyStatus.InProgress,
            cancellationToken);

    private async Task<TransferOutcome> PostAsync(TransferCommand command, CancellationToken cancellationToken)
    {
        var accounts = await db.Accounts
            .Where(a => a.Id == command.SourceAccountId || a.Id == command.DestinationAccountId)
            .ToListAsync(cancellationToken);

        var source = accounts.Single(a => a.Id == command.SourceAccountId);
        var destination = accounts.SingleOrDefault(a => a.Id == command.DestinationAccountId);
        if (destination is null)
        {
            return new TransferOutcome.DestinationNotFound();
        }

        try
        {
            var transaction = Transfer.Post(source, destination, command.Amount, timeProvider);
            db.LedgerTransactions.Add(transaction);
            return new TransferOutcome.Succeeded(transaction.Id, transaction.CreatedAt);
        }
        catch (InsufficientFundsException)
        {
            return new TransferOutcome.InsufficientFunds();
        }
        catch (CurrencyMismatchException ex)
        {
            return new TransferOutcome.CurrencyMismatch(ex.Expected, ex.Actual);
        }
    }

    private async Task ReleaseAsync(IdempotencyRecord claim)
    {
        try
        {
            await idempotency.ReleaseAsync(claim, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not release idempotency claim {Key}; it expires after its lease", claim.Key);
        }
    }
}