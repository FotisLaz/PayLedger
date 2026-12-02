using PayLedger.Core.Idempotency;

namespace PayLedger.Infrastructure.Idempotency;

public abstract record IdempotencyBegin
{
    private IdempotencyBegin()
    {
    }

    public sealed record Claimed(IdempotencyRecord Record) : IdempotencyBegin;

    public sealed record Replay(StoredResponse Response) : IdempotencyBegin;

    public sealed record Mismatch : IdempotencyBegin;

    public sealed record InProgress : IdempotencyBegin;
}