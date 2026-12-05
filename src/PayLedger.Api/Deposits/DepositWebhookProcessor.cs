using Microsoft.EntityFrameworkCore;

using PayLedger.Api.Concurrency;
using PayLedger.Core.Deposits;
using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Provider;

namespace PayLedger.Api.Deposits;

// Applies a verified provider event to its deposit. The processed event id, the deposit's new state, the ledger
// entries, the balances and the outbox event commit in one transaction, so an event takes effect exactly once.
public sealed class DepositWebhookProcessor(
    PayLedgerDbContext db,
    SettlementAccounts settlements,
    OutboxWriter outbox,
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

                    var deposit = await db.Deposits.SingleAsync(d => d.Id == depositId, ct);
                    return await ApplyAsync(deposit, webhookEvent, settlementId, ct);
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

    private async Task<WebhookResult> ApplyAsync(
        Deposit deposit, ProviderWebhookEvent webhookEvent, Guid settlementId, CancellationToken cancellationToken)
    {
        if (deposit.Status != DepositStatus.Pending)
        {
            logger.LogInformation(
                "Ignoring {Type} event {EventId}: deposit {DepositId} is already {Status}", webhookEvent.Type, webhookEvent.Id, deposit.Id, deposit.Status);
            return WebhookResult.Ignored;
        }

        if (webhookEvent.Amount != deposit.Amount
            || webhookEvent.Currency != deposit.Currency.Code
            || (deposit.ProviderChargeId is { } chargeId && chargeId != webhookEvent.ChargeId))
        {
            logger.LogError(
                "Ignoring event {EventId}: it doesn't match deposit {DepositId} (charge {EventCharge} {EventAmount} {EventCurrency})",
                webhookEvent.Id, deposit.Id, webhookEvent.ChargeId, webhookEvent.Amount, webhookEvent.Currency);
            return WebhookResult.Ignored;
        }

        switch (webhookEvent.Type)
        {
            case ProviderWebhookEvent.ChargeSucceeded:
                deposit.AttachCharge(webhookEvent.ChargeId!);
                var accounts = await db.Accounts
                    .Where(a => a.Id == deposit.AccountId || a.Id == settlementId)
                    .ToListAsync(cancellationToken);
                db.LedgerTransactions.Add(deposit.Succeed(
                    accounts.Single(a => a.Id == deposit.AccountId), accounts.Single(a => a.Id == settlementId), timeProvider));
                outbox.Enqueue(WebhookEventTypes.DepositSucceeded, DepositDto.From(deposit));
                return WebhookResult.Applied;

            case ProviderWebhookEvent.ChargeFailed:
                deposit.AttachCharge(webhookEvent.ChargeId!);
                deposit.Fail(string.IsNullOrWhiteSpace(webhookEvent.FailureReason) ? "charge_failed" : webhookEvent.FailureReason, timeProvider);
                outbox.Enqueue(WebhookEventTypes.DepositFailed, DepositDto.From(deposit));
                return WebhookResult.Applied;

            default:
                logger.LogWarning("Ignoring event {EventId} of unknown type {Type}", webhookEvent.Id, webhookEvent.Type);
                return WebhookResult.Ignored;
        }
    }
}