using System.Diagnostics;

using Microsoft.Extensions.Options;

using PayLedger.Api.Telemetry;
using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Webhooks;

namespace PayLedger.Api.Outbox;

// Turns committed outbox messages into signed webhooks. Stage 1 expands each message into one delivery per active
// subscription. Stage 2 claims due deliveries, sends them, and records each result. Delivery is at least once:
// subscribers dedupe on the event id.
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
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
            // The host is shutting down. Sends already started have finished and been saved; nothing new was claimed.
        }
    }

    // Drains both stages. A failed run is logged and the next tick tries again; an unhandled exception here would
    // stop the whole host.
    public async Task<DispatchReport?> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var expanded = await ExpandAllAsync(cancellationToken);
            var report = new DispatchReport(expanded, 0, 0, 0, 0, 0);

            DispatchReport batch;
            do
            {
                batch = await DeliverBatchAsync(cancellationToken);
                report = Add(report, batch);
            }
            while (Claimed(batch) == options.Value.BatchSize && !cancellationToken.IsCancellationRequested);

            return report;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (SqlErrors.ErrorNumber(ex) is { } sqlError)
        {
            logger.LogError(
                "Outbox dispatch failed with {ErrorType} (SQL error {SqlError}); the next run is in {Interval}",
                ex.GetType().Name,
                sqlError,
                options.Value.PollInterval);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Outbox dispatch failed; the next run is in {Interval}", options.Value.PollInterval);
            return null;
        }
    }

    private async Task<int> ExpandAllAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var total = 0;
        int expanded;
        do
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            expanded = await scope.ServiceProvider.GetRequiredService<OutboxStore>()
                .ExpandAsync(settings.BatchSize, settings.ClaimLease, cancellationToken);
            total += expanded;
        }
        while (expanded == settings.BatchSize);

        return total;
    }

    private async Task<DispatchReport> DeliverBatchAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<OutboxStore>();
        var client = scope.ServiceProvider.GetRequiredService<WebhookClient>();

        // Shutdown only stops new claims. Sends that have started run to completion, bounded by DeliveryTimeout, which
        // is well under the host's shutdown timeout, and their results are saved without the stopping token.
        // Otherwise a delivery the subscriber already accepted would be sent again after its lease.
        var claimed = await store.ClaimDeliveriesAsync(settings.BatchSize, settings.ClaimLease, cancellationToken);

        // Sent concurrently with no transaction open. The DbContext isn't touched until every send has finished.
        var results = await Task.WhenAll(claimed.Select(c => SendAsync(client, c, CancellationToken.None)));

        int delivered = 0, failed = 0, deadLettered = 0, cancelled = 0, lost = 0;
        for (var i = 0; i < claimed.Count; i++)
        {
            var c = claimed[i];
            Apply(c, results[i], settings.RetryPolicy());
            if (!await store.SaveAttemptAsync(c.Delivery, CancellationToken.None))
            {
                lost++;
                logger.LogWarning(
                    "Delivery {DeliveryId} of event {EventId} was claimed by another dispatcher after its lease ran out; the subscriber may get the event twice",
                    c.Delivery.Id,
                    c.EventId);
                continue;
            }

            switch (c.Delivery.Status)
            {
                case WebhookDeliveryStatus.Delivered:
                    delivered++;
                    break;
                case WebhookDeliveryStatus.Cancelled:
                    cancelled++;
                    break;
                case WebhookDeliveryStatus.DeadLettered:
                    deadLettered++;
                    logger.LogError(
                        "Delivery {DeliveryId} of {EventType} event {EventId} to subscription {SubscriptionId} is dead-lettered after {Attempts} attempts: {LastError}",
                        c.Delivery.Id,
                        c.EventType,
                        c.EventId,
                        c.Delivery.SubscriptionId,
                        c.Delivery.Attempts,
                        c.Delivery.LastError);
                    break;
                default:
                    failed++;
                    logger.LogWarning(
                        "Delivery {DeliveryId} of event {EventId} to subscription {SubscriptionId} failed on attempt {Attempt}: {Error}. Next attempt at {NextAttemptAt}",
                        c.Delivery.Id,
                        c.EventId,
                        c.Delivery.SubscriptionId,
                        c.Delivery.Attempts,
                        c.Delivery.LastError,
                        c.Delivery.NextAttemptAt);
                    break;
            }
        }

        return new DispatchReport(0, delivered, failed, deadLettered, cancelled, lost);
    }

    // Null when the subscription was deactivated after the delivery was created: nothing is sent.
    private static async Task<DeliveryResult?> SendAsync(WebhookClient client, ClaimedDelivery c, CancellationToken cancellationToken)
    {
        if (!c.SubscriptionActive)
        {
            return null;
        }

        // Each attempt is a trace of its own. Whatever span happens to be current here, such as a test's, is not its
        // cause, so it is cleared for the attempt and put back afterwards.
        var ambient = Activity.Current;
        Activity.Current = null;
        try
        {
            using var activity = PayLedgerTelemetry.Source.StartActivity(
                "webhook deliver",
                ActivityKind.Producer,
                parentContext: default,
                tags:
                [
                    new(OutboxWriter.EventIdTag, c.EventId.ToString()),
                    new("payledger.event_type", c.EventType),
                    new("payledger.delivery_id", c.Delivery.Id.ToString()),
                    new("payledger.subscription_id", c.Delivery.SubscriptionId.ToString()),
                    new("webhook.attempt", c.Delivery.Attempts),
                ],
                links: LinkToWriter(c.TraceParent));

            var result = await client.SendAsync(c.Url, c.Secret, c.EventId, c.Delivery.Attempts, c.Payload, cancellationToken);
            activity?.SetTag("webhook.outcome", result.Delivered ? "delivered" : "failed");
            if (!result.Delivered)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
            }

            return result;
        }
        finally
        {
            Activity.Current = ambient;
        }
    }

    // A link, not a parent: retries can run hours after the request, and one trace shouldn't stretch over all of them.
    // A missing or unreadable trace parent only means there is no link.
    private static ActivityLink[] LinkToWriter(string? traceParent) =>
        traceParent is not null && ActivityContext.TryParse(traceParent, traceState: null, out var writer)
            ? [new ActivityLink(writer)]
            : [];

    private void Apply(ClaimedDelivery claimed, DeliveryResult? result, DeliveryRetryPolicy policy)
    {
        if (result is null)
        {
            claimed.Delivery.Cancel(timeProvider);
        }
        else if (result.Delivered)
        {
            claimed.Delivery.MarkDelivered(timeProvider);
        }
        else
        {
            claimed.Delivery.RecordFailure(result.Error!, policy, Random.Shared.NextDouble(), timeProvider);
        }
    }

    private static int Claimed(DispatchReport batch) =>
        batch.Delivered + batch.Failed + batch.DeadLettered + batch.Cancelled + batch.LostClaims;

    private static DispatchReport Add(DispatchReport a, DispatchReport b) => new(
        a.Expanded + b.Expanded,
        a.Delivered + b.Delivered,
        a.Failed + b.Failed,
        a.DeadLettered + b.DeadLettered,
        a.Cancelled + b.Cancelled,
        a.LostClaims + b.LostClaims);
}