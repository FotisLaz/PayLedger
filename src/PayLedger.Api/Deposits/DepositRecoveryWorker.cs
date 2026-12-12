using System.Diagnostics;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using PayLedger.Api.Concurrency;
using PayLedger.Api.Telemetry;
using PayLedger.Core.Deposits;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Provider;

namespace PayLedger.Api.Deposits;

// The safety net under the provider's webhook: asks the provider about deposits that stayed Pending past MinAge and
// applies the answer through the same DepositResolver as the webhook. An outage never fails a deposit, and neither
// does "not found" for a deposit the provider gave a charge id.
public sealed class DepositRecoveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<DepositRecoveryOptions> options,
    PayLedgerMetrics metrics,
    TimeProvider timeProvider,
    ILogger<DepositRecoveryWorker> logger) : BackgroundService
{
    public const string SpanName = "deposit recovery";
    public const string ApplySpanName = "deposit recovery apply";

    private readonly OncePerMinute _logLine = new(timeProvider);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.PollInterval, timeProvider);
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    // One run is one root span, with counts as its only tags: no deposit ids, amounts or reasons. Whatever span is
    // current here, such as a test's, is not its cause, so it is cleared for the run and put back afterwards.
    public async Task<RecoveryReport?> RunOnceAsync(CancellationToken cancellationToken)
    {
        var ambient = Activity.Current;
        Activity.Current = null;
        try
        {
            using var activity = PayLedgerTelemetry.Source.StartActivity(SpanName, ActivityKind.Internal, parentContext: default);
            var report = await DrainAsync(cancellationToken);
            if (report is null)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                metrics.DepositsOverdueCounted(null);
                return null;
            }

            activity?.SetTag("payledger.recovery.claimed", report.Claimed);
            activity?.SetTag("payledger.recovery.succeeded", report.Succeeded);
            activity?.SetTag("payledger.recovery.failed", report.Failed);
            activity?.SetTag("payledger.recovery.pending", report.Pending);
            activity?.SetTag("payledger.recovery.unavailable", report.Unavailable);
            activity?.SetTag("payledger.recovery.errored", report.Errored);
            await CountOverdueAsync(cancellationToken);
            return report;
        }
        finally
        {
            Activity.Current = ambient;
        }
    }

    // Drains every due deposit. A failed run is logged and the next tick tries again; claimed deposits it didn't
    // finish come back when their lease runs out. An unhandled exception here would stop the whole host.
    private async Task<RecoveryReport?> DrainAsync(CancellationToken cancellationToken)
    {
        try
        {
            var report = RecoveryReport.Empty;
            RecoveryReport batch;
            do
            {
                batch = await RunBatchAsync(cancellationToken);
                report = report.Add(batch);
            }
            while (batch.Claimed == options.Value.BatchSize && !cancellationToken.IsCancellationRequested);

            return report;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (SqlErrors.ErrorNumber(ex) is { } sqlError)
        {
            logger.LogError(
                "Deposit recovery failed with {ErrorType} (SQL error {SqlError}); the next run is in {Interval}",
                ex.GetType().Name,
                sqlError,
                options.Value.PollInterval);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Deposit recovery failed; the next run is in {Interval}", options.Value.PollInterval);
            return null;
        }
    }

    // Feeds deposits_pending_overdue. A failed count leaves the gauge empty rather than showing an old number. The same
    // count goes to the log once a minute, zero included, because the Azure alerts read logs (docs/runbook.md).
    private async Task CountOverdueAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var overdue = await scope.ServiceProvider.GetRequiredService<DepositRecoveryStore>()
                .CountOverdueAsync(options.Value.MinAge, cancellationToken);
            metrics.DepositsOverdueCounted(overdue);
            if (_logLine.TryTake())
            {
                logger.LogInformation("Overdue deposits: {OverdueDeposits} still pending", overdue);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (SqlErrors.ErrorNumber(ex) is { } sqlError)
        {
            metrics.DepositsOverdueCounted(null);
            logger.LogWarning("Counting overdue deposits failed with {ErrorType} (SQL error {SqlError})", ex.GetType().Name, sqlError);
        }
        catch (Exception ex)
        {
            metrics.DepositsOverdueCounted(null);
            logger.LogWarning(ex, "Counting overdue deposits failed");
        }
    }

    private async Task<RecoveryReport> RunBatchAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        IReadOnlyList<Guid> claimed;
        var lookups = new Dictionary<Guid, ChargeLookup>();

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            claimed = await scope.ServiceProvider.GetRequiredService<DepositRecoveryStore>()
                .ClaimAsync(settings.BatchSize, settings.MinAge, settings.ClaimLease, cancellationToken);
            if (claimed.Count == 0)
            {
                return RecoveryReport.Empty;
            }

            // No transaction is open while the provider is asked.
            var provider = scope.ServiceProvider.GetRequiredService<ProviderClient>();
            var answers = new ChargeLookup[claimed.Count];
            await Parallel.ForAsync(
                0,
                claimed.Count,
                new ParallelOptions { MaxDegreeOfParallelism = settings.LookupConcurrency, CancellationToken = cancellationToken },
                async (i, ct) => answers[i] = await provider.FindChargeAsync(claimed[i], ct));
            for (var i = 0; i < claimed.Count; i++)
            {
                lookups[claimed[i]] = answers[i];
            }
        }

        var outcomes = new List<RecoveryOutcome>(claimed.Count);
        foreach (var depositId in claimed)
        {
            outcomes.Add(await TryApplyAsync(depositId, lookups[depositId], cancellationToken));
        }

        return new RecoveryReport(
            claimed.Count,
            outcomes.Count(o => o == RecoveryOutcome.Succeeded),
            outcomes.Count(o => o == RecoveryOutcome.Failed),
            outcomes.Count(o => o == RecoveryOutcome.Pending),
            outcomes.Count(o => o == RecoveryOutcome.Unavailable),
            outcomes.Count(o => o == RecoveryOutcome.AlreadyFinal),
            outcomes.Count(o => o == RecoveryOutcome.Errored));
    }

    // One deposit that can't be applied mustn't hold up the rest of its batch, which would otherwise wait for the
    // lease and, with no ORDER BY in the claim, could come back behind the same deposit every time. It keeps its
    // claim and is checked again when the lease runs out. Like a failed run, the log has the exception type and SQL
    // error number only, because SQL Server's message can carry row values.
    private async Task<RecoveryOutcome> TryApplyAsync(Guid depositId, ChargeLookup lookup, CancellationToken cancellationToken)
    {
        try
        {
            return await ApplyAsync(depositId, lookup, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (SqlErrors.ErrorNumber(ex) is { } sqlError)
        {
            logger.LogError(
                "Applying recovery to deposit {DepositId} failed with {ErrorType} (SQL error {SqlError}); it is checked again when its lease runs out",
                depositId,
                ex.GetType().Name,
                sqlError);
            return RecoveryOutcome.Errored;
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Applying recovery to deposit {DepositId} failed with {ErrorType}; it is checked again when its lease runs out",
                depositId,
                ex.GetType().Name);
            return RecoveryOutcome.Errored;
        }
    }

    // Each deposit in a scope and transaction of its own. A webhook resolving the same deposit at the same moment
    // makes one of the two saves conflict on the deposit's rowversion; the loser reloads and finds it finished.
    private async Task<RecoveryOutcome> ApplyAsync(Guid depositId, ChargeLookup lookup, CancellationToken cancellationToken)
    {
        // A child of the run, so an outbox event written here gets its own writer span to link to (ADR 0010).
        using var activity = PayLedgerTelemetry.Source.StartActivity(ApplySpanName);
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<PayLedgerDbContext>();
        var resolver = services.GetRequiredService<DepositResolver>();

        Guid settlementId = default;
        if (lookup is ChargeLookup.Found { Charge.Status: ProviderChargeStatus.Succeeded })
        {
            var currency = await db.Deposits.AsNoTracking().Where(d => d.Id == depositId).Select(d => d.Currency).SingleAsync(cancellationToken);
            settlementId = await services.GetRequiredService<SettlementAccounts>().GetOrCreateAsync(currency, cancellationToken);
        }

        var result = await services.GetRequiredService<OptimisticRetry>().SaveAsync(
            "deposit recovery",
            async ct =>
            {
                var deposit = await db.Deposits.SingleAsync(d => d.Id == depositId, ct);
                if (deposit.Status != DepositStatus.Pending)
                {
                    return RecoveryOutcome.AlreadyFinal;
                }

                return lookup switch
                {
                    ChargeLookup.Found found => await ApplyChargeAsync(resolver, deposit, found.Charge, settlementId, ct),
                    ChargeLookup.NotFound => ApplyNotFound(resolver, deposit),
                    _ => Recheck(deposit, RecoveryOutcome.Unavailable),
                };
            },
            cancellationToken);

        if (result.Status != SaveStatus.Saved)
        {
            logger.LogWarning("Recovery of deposit {DepositId} kept conflicting; it is checked again when its lease runs out", depositId);
            return RecoveryOutcome.Pending;
        }

        return result.Value;
    }

    private async Task<RecoveryOutcome> ApplyChargeAsync(
        DepositResolver resolver, Deposit deposit, ProviderCharge charge, Guid settlementId, CancellationToken cancellationToken)
    {
        var resolution = await resolver.ApplyAsync(deposit, charge, settlementId, "recovery check", cancellationToken);
        if (resolution != DepositResolution.Applied)
        {
            return Recheck(deposit, RecoveryOutcome.Pending);
        }

        logger.LogInformation("Recovery found deposit {DepositId} {Status} at the provider", deposit.Id, deposit.Status);
        return deposit.Status == DepositStatus.Succeeded ? RecoveryOutcome.Succeeded : RecoveryOutcome.Failed;
    }

    private RecoveryOutcome ApplyNotFound(DepositResolver resolver, Deposit deposit)
    {
        if (deposit.ProviderChargeId is { } chargeId)
        {
            logger.LogError(
                "The provider has no record of accepted charge {ChargeId} for deposit {DepositId}. It stays Pending for a person to resolve",
                chargeId,
                deposit.Id);
            return Recheck(deposit, RecoveryOutcome.Pending);
        }

        if (timeProvider.GetUtcNow() - deposit.CreatedAt < options.Value.NotFoundGrace)
        {
            return Recheck(deposit, RecoveryOutcome.Pending);
        }

        resolver.FailUncharged(deposit);
        logger.LogWarning(
            "Deposit {DepositId} failed: the provider has no charge for it after {Grace}", deposit.Id, options.Value.NotFoundGrace);
        return RecoveryOutcome.Failed;
    }

    private RecoveryOutcome Recheck(Deposit deposit, RecoveryOutcome outcome)
    {
        deposit.ScheduleRecheck(options.Value.RecheckBackoff().DelayAfter(Math.Max(deposit.RecoveryChecks, 1), Random.Shared.NextDouble()), timeProvider);
        return outcome;
    }
}