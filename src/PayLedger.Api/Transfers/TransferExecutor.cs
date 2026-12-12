using Microsoft.EntityFrameworkCore;

using PayLedger.Api.Concurrency;
using PayLedger.Api.Telemetry;
using PayLedger.Core.Idempotency;
using PayLedger.Core.Ledger;
using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Idempotency;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Api.Transfers;

public sealed class TransferExecutor(
    PayLedgerDbContext db,
    IdempotencyStore idempotency,
    OutboxWriter outbox,
    OptimisticRetry retry,
    PayLedgerMetrics metrics,
    TimeProvider timeProvider,
    ILogger<TransferExecutor> logger)
{
    // Returns null when the accounts stayed busy for every attempt or the claim was taken over; the client should retry with the same key.
    // Entries, balances, the completed idempotency record and the outbox event are written by one SaveChanges, which is one database transaction.
    public async Task<StoredResponse?> TryExecuteAsync(
        TransferCommand command, IdempotencyRecord claim, Func<TransferOutcome, StoredResponse> render, CancellationToken cancellationToken)
    {
        // The outcome of the attempt that was saved. Earlier attempts that conflicted were rolled back.
        TransferOutcome? outcome = null;
        try
        {
            var result = await retry.SaveAsync(
                "transfer",
                async ct =>
                {
                    var record = await idempotency.FindClaimAsync(claim, ct);
                    if (record is null)
                    {
                        return null;
                    }

                    if (record.Response is { } committed)
                    {
                        return committed;
                    }

                    outcome = await PostAsync(command, ct);
                    record.Complete(render(outcome), timeProvider);
                    return record.Response;
                },
                cancellationToken);

            switch (result.Status)
            {
                case SaveStatus.Saved when result.Value is null:
                case SaveStatus.ClaimLost:
                    metrics.TransferFinished(TransferOutcomeTag.ClaimLost, result.Conflicts);
                    logger.LogWarning("The idempotency claim was taken over before the transfer finished");
                    return null;
                case SaveStatus.Conflicted:
                    metrics.TransferFinished(TransferOutcomeTag.Conflict, result.Conflicts);
                    await idempotency.TryReleaseAsync(claim);
                    return null;
                default:
                    metrics.TransferFinished(TransferOutcomeTag.For(outcome!), result.Conflicts);
                    return result.Value;
            }
        }
        catch (Exception)
        {
            metrics.TransferFinished(TransferOutcomeTag.Error, conflicts: 0);

            // If the commit went through before the failure, the record is completed and the release does nothing.
            await idempotency.TryReleaseAsync(claim);
            throw;
        }
    }

    private async Task<TransferOutcome> PostAsync(TransferCommand command, CancellationToken cancellationToken)
    {
        // A locking read (ADR 0013). A snapshot read returns the version another transfer is replacing, so the rowversion
        // check would fail after waiting for its commit anyway. This waits for that commit and reads what it wrote.
        // It runs before SaveChanges opens the transaction, so nothing is held while it waits.
        var accounts = await db.Accounts
            .FromSql($"SELECT * FROM [Accounts] WITH (READCOMMITTEDLOCK) WHERE [Id] IN ({command.SourceAccountId}, {command.DestinationAccountId})")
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
            outbox.Enqueue(
                WebhookEventTypes.TransferCompleted,
                new TransferResponse(
                    transaction.Id, source.Id, destination.Id, command.Amount.MinorUnits, command.Amount.Currency.Code, transaction.CreatedAt));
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
}