namespace PayLedger.Infrastructure.Outbox;

public sealed record PendingCounts(long Messages, long Deliveries);