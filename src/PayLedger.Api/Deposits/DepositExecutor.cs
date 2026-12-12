using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using PayLedger.Api.Concurrency;
using PayLedger.Core.Deposits;
using PayLedger.Core.Idempotency;
using PayLedger.Core.Ledger;
using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Idempotency;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Provider;

namespace PayLedger.Api.Deposits;

// Commit 1 stores the deposit as Pending. Then the provider is called with the deposit id as its Idempotency-Key.
// Commit 2 records the provider's answer and completes the idempotency claim. When the provider's answer is unknown,
// the deposit stays Pending and the claim is released, so a retry with the same key finds the same deposit and sends
// the provider the same key again, as long as the deposit is younger than DepositRecovery:MinAge. From then on the
// recovery worker owns it: a retry gets its current state, and only the worker asks the provider about it. That way no
// POST of ours can still be in flight when the worker decides the provider has no charge.
public sealed class DepositExecutor(
    PayLedgerDbContext db,
    IdempotencyStore idempotency,
    OutboxWriter outbox,
    OptimisticRetry retry,
    ProviderClient provider,
    IOptions<DepositRecoveryOptions> recovery,
    TimeProvider timeProvider,
    ILogger<DepositExecutor> logger)
{
    public async Task<DepositResult> ExecuteAsync(
        DepositCommand command, IdempotencyRecord claim, Func<DepositOutcome, StoredResponse> render, CancellationToken cancellationToken)
    {
        try
        {
            Deposit deposit;
            try
            {
                deposit = await FindOrRequestAsync(command, cancellationToken);
            }
            catch (CurrencyMismatchException ex)
            {
                return await CompleteAsync(claim, _ => Task.FromResult(render(new DepositOutcome.CurrencyMismatch(ex.Expected, ex.Actual))), cancellationToken);
            }

            if (!deposit.Matches(command.AccountId, command.Amount))
            {
                await idempotency.TryReleaseAsync(claim);
                return new DepositResult.KeyReused();
            }

            ChargeOutcome? charge = null;
            if (deposit.Status == DepositStatus.Pending && deposit.ProviderChargeId is null && !OwnedByRecovery(deposit))
            {
                charge = await provider.CreateChargeAsync(deposit.Id, deposit.Money, cancellationToken);
                if (charge is ChargeOutcome.Unavailable)
                {
                    await idempotency.TryReleaseAsync(claim);
                    return new DepositResult.ProviderUnavailable();
                }
            }

            return await CompleteAsync(claim, ct => ApplyAsync(deposit.Id, charge, render, ct), cancellationToken);
        }
        catch (Exception)
        {
            // If commit 2 went through before the failure, the record is completed and the release does nothing.
            await idempotency.TryReleaseAsync(claim);
            throw;
        }
    }

    private async Task<Deposit> FindOrRequestAsync(DepositCommand command, CancellationToken cancellationToken)
    {
        if (await FindAsync(command, cancellationToken) is { } existing)
        {
            return existing;
        }

        db.ChangeTracker.Clear();
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == command.AccountId, cancellationToken);
        var deposit = Deposit.Request(account, command.Amount, command.RequestedBy, command.IdempotencyKey, timeProvider);
        db.Deposits.Add(deposit);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return deposit;
        }
        catch (DbUpdateException ex) when (SqlErrors.IsUniqueViolation(ex))
        {
            // A request whose lease was taken over created it at the same moment.
            db.ChangeTracker.Clear();
            return await FindAsync(command, cancellationToken)
                ?? throw new InvalidOperationException($"Deposit for key {command.IdempotencyKey} was created and then disappeared.");
        }
    }

    private bool OwnedByRecovery(Deposit deposit) => timeProvider.GetUtcNow() - deposit.CreatedAt >= recovery.Value.MinAge;

    private Task<Deposit?> FindAsync(DepositCommand command, CancellationToken cancellationToken) =>
        db.Deposits.AsNoTracking()
            .SingleOrDefaultAsync(d => d.RequestedBy == command.RequestedBy && d.IdempotencyKey == command.IdempotencyKey, cancellationToken);

    // Reloads the deposit on every attempt: a webhook may have resolved it while the provider call was in flight.
    private async Task<StoredResponse> ApplyAsync(
        Guid depositId, ChargeOutcome? charge, Func<DepositOutcome, StoredResponse> render, CancellationToken cancellationToken)
    {
        var deposit = await db.Deposits.SingleAsync(d => d.Id == depositId, cancellationToken);

        switch (charge)
        {
            case ChargeOutcome.Accepted accepted:
                deposit.AttachCharge(accepted.ChargeId);
                break;
            case ChargeOutcome.Rejected rejected when deposit.Status == DepositStatus.Pending:
                deposit.Fail(rejected.Reason, timeProvider);
                var failed = DepositDto.From(deposit);
                outbox.Enqueue(WebhookEventTypes.DepositFailed, failed);
                return render(new DepositOutcome.Rejected(failed));
        }

        return render(new DepositOutcome.Accepted(DepositDto.From(deposit)));
    }

    private async Task<DepositResult> CompleteAsync(
        IdempotencyRecord claim, Func<CancellationToken, Task<StoredResponse>> work, CancellationToken cancellationToken)
    {
        var result = await retry.SaveAsync(
            "deposit",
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

                record.Complete(await work(ct), timeProvider);
                return record.Response;
            },
            cancellationToken);

        switch (result.Status)
        {
            case SaveStatus.Saved when result.Value is null:
            case SaveStatus.ClaimLost:
                logger.LogWarning("The idempotency claim was taken over before the deposit finished");
                return new DepositResult.Busy();
            case SaveStatus.Conflicted:
                await idempotency.TryReleaseAsync(claim);
                return new DepositResult.Busy();
            default:
                return new DepositResult.Completed(result.Value!);
        }
    }
}