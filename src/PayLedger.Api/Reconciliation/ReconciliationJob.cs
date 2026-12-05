using Microsoft.Extensions.Options;

using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Reconciliation;

namespace PayLedger.Api.Reconciliation;

public sealed class ReconciliationJob(
    IServiceScopeFactory scopeFactory,
    IOptions<ReconciliationOptions> options,
    TimeProvider timeProvider,
    ILogger<ReconciliationJob> logger) : BackgroundService
{
    private const int IdsInLog = 10;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.Interval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is shutting down, which isn't an error.
        }
    }

    // A failed run is logged and the next tick tries again. An unhandled exception here would stop the whole host.
    public async Task<ReconciliationReport?> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var report = await scope.ServiceProvider.GetRequiredService<LedgerReconciler>().RunAsync(cancellationToken);
            Log(report);
            return report;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (SqlErrors.ErrorNumber(ex) is { } sqlError)
        {
            logger.LogError(
                "Reconciliation run failed with {ErrorType} (SQL error {SqlError}); the next run is in {Interval}",
                ex.GetType().Name,
                sqlError,
                options.Value.Interval);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Reconciliation run failed; the next run is in {Interval}", options.Value.Interval);
            return null;
        }
    }

    private void Log(ReconciliationReport report)
    {
        if (report.IsBalanced)
        {
            logger.LogInformation(
                "Reconciliation found no mismatches in {AccountsChecked} accounts and {TransactionsChecked} transactions",
                report.AccountsChecked,
                report.TransactionsChecked);
            return;
        }

        logger.LogError(
            "Reconciliation found {AccountMismatchCount} account mismatches and {UnbalancedTransactionCount} unbalanced transactions. "
                + "First accounts: {AccountIds}. First transactions: {TransactionIds}",
            report.AccountMismatchCount,
            report.UnbalancedTransactionCount,
            report.AccountMismatches.Take(IdsInLog).Select(m => m.AccountId),
            report.UnbalancedTransactions.Take(IdsInLog).Select(t => t.TransactionId));
    }
}