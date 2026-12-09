using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Deposits;
using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Provider;

namespace PayLedger.Api.Deposits;

// The one place a provider's answer changes a deposit, whether it came in a webhook or from the recovery worker.
// The caller loads the deposit tracked and saves afterwards. Only a Pending deposit changes, and the deposit's
// rowversion makes the second of two concurrent callers reload and find it finished, so it moves money once.
public sealed class DepositResolver(
    PayLedgerDbContext db, OutboxWriter outbox, TimeProvider timeProvider, ILogger<DepositResolver> logger)
{
    public async Task<DepositResolution> ApplyAsync(
        Deposit deposit, ProviderCharge charge, Guid settlementId, string source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deposit);
        ArgumentNullException.ThrowIfNull(charge);

        if (deposit.Status != DepositStatus.Pending)
        {
            if (deposit.Status == DepositStatus.Failed && charge.Status == ProviderChargeStatus.Succeeded)
            {
                logger.LogError(
                    "The provider reports charge {ChargeId} succeeded ({Source}) for deposit {DepositId}, which is already Failed. "
                        + "The customer may have paid without being credited; the provider report lists it",
                    charge.ChargeId,
                    source,
                    deposit.Id);
            }
            else
            {
                logger.LogInformation("Ignoring {Source}: deposit {DepositId} is already {Status}", source, deposit.Id, deposit.Status);
            }

            return DepositResolution.AlreadyFinal;
        }

        if (charge.Amount != deposit.Amount
            || charge.Currency != deposit.Currency.Code
            || (deposit.ProviderChargeId is { } chargeId && chargeId != charge.ChargeId))
        {
            logger.LogError(
                "Ignoring {Source}: it doesn't match deposit {DepositId} (charge {ChargeId} {Amount} {Currency})",
                source,
                deposit.Id,
                charge.ChargeId,
                charge.Amount,
                charge.Currency);
            return DepositResolution.Mismatch;
        }

        switch (charge.Status)
        {
            case ProviderChargeStatus.Succeeded:
                deposit.AttachCharge(charge.ChargeId);
                var accounts = await db.Accounts
                    .Where(a => a.Id == deposit.AccountId || a.Id == settlementId)
                    .ToListAsync(cancellationToken);
                db.LedgerTransactions.Add(deposit.Succeed(
                    accounts.Single(a => a.Id == deposit.AccountId), accounts.Single(a => a.Id == settlementId), timeProvider));
                outbox.Enqueue(WebhookEventTypes.DepositSucceeded, DepositDto.From(deposit));
                return DepositResolution.Applied;

            case ProviderChargeStatus.Failed:
                deposit.AttachCharge(charge.ChargeId);
                deposit.Fail(string.IsNullOrWhiteSpace(charge.FailureReason) ? "charge_failed" : charge.FailureReason, timeProvider);
                outbox.Enqueue(WebhookEventTypes.DepositFailed, DepositDto.From(deposit));
                return DepositResolution.Applied;

            default:
                return DepositResolution.StillPending;
        }
    }

    // For a deposit the provider has no charge for, past the grace period. One with a charge id never gets here: the
    // provider accepted that charge, so money may have moved.
    public void FailUncharged(Deposit deposit)
    {
        ArgumentNullException.ThrowIfNull(deposit);
        if (deposit.ProviderChargeId is not null)
        {
            throw new DepositStateException($"Deposit {deposit.Id} has charge {deposit.ProviderChargeId}, so it can't fail as uncharged.");
        }

        deposit.Fail(Deposit.ChargeNotFoundReason, timeProvider);
        outbox.Enqueue(WebhookEventTypes.DepositFailed, DepositDto.From(deposit));
    }
}