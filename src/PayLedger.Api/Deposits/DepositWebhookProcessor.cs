using Microsoft.EntityFrameworkCore;

using PayLedger.Api.Concurrency;
using PayLedger.Core.Deposits;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Provider;

namespace PayLedger.Api.Deposits;

// Applies a verified provider event to its deposit. The processed event id, the deposit's new state, the ledger
// entries, the balances and the outbox event commit in one transaction, so an event takes effect exactly once.
public sealed class DepositWebhookProcessor(
    PayLedgerDbContext db,
    SettlementAccounts settlements,
    DepositResolver resolver,
    OptimisticRetry retry,
    TimeProvider timeProvider,
    ILogger<DepositWebhookProcessor> logger)
{
    public async Task<WebhookResult> ProcessAsync(ProviderWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        var eventId = webhookEvent.Id!;
        if (await db.ProcessedWebhookEvents.AnyAsync(e => e.EventId == eventId, cancellationToken))
        {
            return WebhookResult.AlreadyProcessed;
        }

        // The deposit is committed before the provider hears of it, so an unknown reference won't become known
        // later. It isn't recorded: there is no deposit to tie it to.
        var depositId = Guid.TryParse(webhookEvent.Reference, out var id) ? id : Guid.Empty;
        var currency = await db.Deposits.AsNoTracking()
            .Where(d => d.Id == depositId)
            .Select(d => d.Currency)
            .SingleOrDefaultAsync(cancellationToken);
        if (currency is null)
        {
            logger.LogWarning("Provider event {EventId} has an unknown deposit reference {Reference}", eventId, webhookEvent.Reference);
            return WebhookResult.UnknownDepositReference;
        }

        var settlementId = await settlements.GetOrCreateAsync(currency, cancellationToken);

        try
        {
            var result = await retry.SaveInTransactionAsync(
                "provider webhook",
                async ct =>
                {
                    // The event id is the first write. A concurrent delivery of the same event waits on this key and
                    // gets a unique violation once this transaction commits, before it touches the deposit or an account.
                    db.ProcessedWebhookEvents.Add(ProcessedWebhookEvent.Record(eventId, depositId, timeProvider));
                    await db.SaveChangesAsync(ct);

                    if (ToCharge(webhookEvent) is not { } charge)
                    {
                        logger.LogWarning("Ignoring event {EventId} of unknown type {Type}", eventId, webhookEvent.Type);
                        return WebhookResult.Ignored;
                    }

                    var deposit = await db.Deposits.SingleAsync(d => d.Id == depositId, ct);
                    var resolution = await resolver.ApplyAsync(deposit, charge, settlementId, $"{webhookEvent.Type} event {eventId}", ct);
                    return resolution == DepositResolution.Applied ? WebhookResult.Applied : WebhookResult.Ignored;
                },
                cancellationToken);

            return result.Status == SaveStatus.Saved ? result.Value : WebhookResult.Busy;
        }
        catch (DbUpdateException ex) when (SqlErrors.IsUniqueViolation(ex))
        {
            // A delivery of the same event committed first.
            return WebhookResult.AlreadyProcessed;
        }
    }

    private static ProviderCharge? ToCharge(ProviderWebhookEvent webhookEvent)
    {
        ProviderChargeStatus? status = webhookEvent.Type switch
        {
            ProviderWebhookEvent.ChargeSucceeded => ProviderChargeStatus.Succeeded,
            ProviderWebhookEvent.ChargeFailed => ProviderChargeStatus.Failed,
            _ => null,
        };

        return status is { } s
            ? new ProviderCharge(webhookEvent.ChargeId!, webhookEvent.Reference!, webhookEvent.Amount, webhookEvent.Currency!, s, webhookEvent.FailureReason)
            : null;
    }
}