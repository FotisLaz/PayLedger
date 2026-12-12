using Microsoft.Extensions.Options;

using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Api.Telemetry;

// Feeds outbox_pending. It counts once at startup and then on every interval, whether or not anything exports. The same
// count goes to the log once a minute, zero included, because the Azure alerts read logs (docs/runbook.md).
public sealed class OutboxPendingMonitor(
    IServiceScopeFactory scopeFactory,
    PayLedgerMetrics metrics,
    IOptions<TelemetryOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxPendingMonitor> logger) : BackgroundService
{
    private readonly OncePerMinute _logLine = new(timeProvider);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.OutboxPendingInterval, timeProvider);
        try
        {
            do
            {
                await RefreshAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var pending = await scope.ServiceProvider.GetRequiredService<OutboxStore>().CountPendingAsync(cancellationToken);
            metrics.OutboxPendingCounted(pending);
            if (_logLine.TryTake())
            {
                logger.LogInformation(
                    "Outbox backlog: {PendingMessages} messages and {PendingDeliveries} deliveries pending", pending.Messages, pending.Deliveries);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (SqlErrors.ErrorNumber(ex) is { } sqlError)
        {
            metrics.OutboxPendingCounted(null);
            logger.LogWarning("Counting the outbox backlog failed with {ErrorType} (SQL error {SqlError})", ex.GetType().Name, sqlError);
        }
        catch (Exception ex)
        {
            metrics.OutboxPendingCounted(null);
            logger.LogWarning(ex, "Counting the outbox backlog failed");
        }
    }
}