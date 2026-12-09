using System.Diagnostics.Metrics;

using PayLedger.Infrastructure.Outbox;

namespace PayLedger.Api.Telemetry;

// Tags are low-cardinality on purpose: no account, user, event or idempotency ids and no URLs.
public sealed class PayLedgerMetrics
{
    public const string MeterName = "PayLedger.Api";
    public const string OutcomeTag = "outcome";
    public const string StageTag = "stage";
    public const string MessageStage = "message";
    public const string DeliveryStage = "delivery";

    private readonly Counter<long> _transfers;
    private readonly Counter<long> _transferConflicts;
    private volatile PendingCounts? _outboxPending;
    private volatile OverdueCount? _depositsOverdue;

    public PayLedgerMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        var meter = meterFactory.Create(MeterName);
        _transfers = meter.CreateCounter<long>(
            "transfers_total", "{transfer}", "Transfer requests that ran, by outcome. Idempotent replays are not counted.");
        _transferConflicts = meter.CreateCounter<long>(
            "transfer_conflicts_total", "{conflict}", "Transfer attempts that hit a concurrency conflict and ran again or gave up.");
        meter.CreateObservableGauge(
            "outbox_pending",
            ObserveOutboxPending,
            "{item}",
            "Outbox messages not yet expanded and webhook deliveries still pending. A global count: aggregate instances with max.");
        meter.CreateObservableGauge(
            "deposits_pending_overdue",
            ObserveDepositsOverdue,
            "{deposit}",
            "Pending deposits older than DepositRecovery:MinAge, which only the recovery worker can resolve. A global count: aggregate instances with max.");
    }

    public void TransferFinished(string outcome, int conflicts)
    {
        _transfers.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));
        if (conflicts > 0)
        {
            _transferConflicts.Add(conflicts);
        }
    }

    // Null after a failed count, so the gauge reports nothing rather than a stale number.
    public void OutboxPendingCounted(PendingCounts? counts) => _outboxPending = counts;

    // Null after a failed count, like outbox_pending.
    public void DepositsOverdueCounted(long? count) => _depositsOverdue = count is { } value ? new OverdueCount(value) : null;

    // Runs on the exporter's thread, which can't wait for the database, so it reports the last count.
    private IEnumerable<Measurement<long>> ObserveOutboxPending()
    {
        if (_outboxPending is not { } counts)
        {
            return [];
        }

        return
        [
            new(counts.Messages, new KeyValuePair<string, object?>(StageTag, MessageStage)),
            new(counts.Deliveries, new KeyValuePair<string, object?>(StageTag, DeliveryStage)),
        ];
    }

    private IEnumerable<Measurement<long>> ObserveDepositsOverdue() =>
        _depositsOverdue is { } overdue ? [new Measurement<long>(overdue.Value)] : [];

    private sealed record OverdueCount(long Value);
}