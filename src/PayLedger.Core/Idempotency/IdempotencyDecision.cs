namespace PayLedger.Core.Idempotency;

public enum IdempotencyDecision
{
    Replay,
    Mismatch,
    InProgress,
    LeaseExpired,
}