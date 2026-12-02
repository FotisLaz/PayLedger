using System.Diagnostics.CodeAnalysis;

using PayLedger.Core.Ledger;

namespace PayLedger.Core.Idempotency;

// One record per (user, Idempotency-Key). It is claimed before the work starts and completed in the
// same database transaction as the work, so "completed" and "money moved" are always both true or both false.
public sealed class IdempotencyRecord
{
    public const int MaxKeyLength = 100;
    public const int RequestHashLength = 32;

    // How long a claim blocks other requests with the same key if its holder dies before finishing.
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    private IdempotencyRecord()
    {
        Key = null!;
        RequestHash = null!;
    }

    private IdempotencyRecord(Guid userId, string key, byte[] requestHash, DateTimeOffset now)
    {
        UserId = userId;
        Key = key;
        RequestHash = requestHash;
        Status = IdempotencyStatus.InProgress;
        ClaimToken = Guid.NewGuid();
        LockedUntil = now + Lease;
        CreatedAt = now;
    }

    public Guid UserId { get; private set; }

    public string Key { get; private set; }

    public byte[] RequestHash { get; private set; }

    public IdempotencyStatus Status { get; private set; }

    // Changes on every claim, so a holder whose lease was taken over can no longer complete the record.
    public Guid ClaimToken { get; private set; }

    public DateTimeOffset LockedUntil { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public int? ResponseStatusCode { get; private set; }

    public string? ResponseContentType { get; private set; }

    public string? ResponseBody { get; private set; }

    public StoredResponse? Response =>
        Status == IdempotencyStatus.Completed
            ? new StoredResponse(ResponseStatusCode!.Value, ResponseContentType!, ResponseBody!)
            : null;

    public static bool IsValidKey([NotNullWhen(true)] string? key) =>
        key is { Length: > 0 and <= MaxKeyLength } && key.All(c => c is >= '!' and <= '~');

    public static IdempotencyRecord Claim(Guid userId, string key, byte[] requestHash, TimeProvider timeProvider)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("User id cannot be empty.", nameof(userId));
        }

        if (!IsValidKey(key))
        {
            throw new ArgumentException($"An idempotency key is 1 to {MaxKeyLength} printable ASCII characters.", nameof(key));
        }

        ArgumentNullException.ThrowIfNull(requestHash);
        if (requestHash.Length != RequestHashLength)
        {
            throw new ArgumentException($"The request hash must be {RequestHashLength} bytes.", nameof(requestHash));
        }

        return new IdempotencyRecord(userId, key, [.. requestHash], UtcClock.Now(timeProvider));
    }

    public IdempotencyDecision Evaluate(ReadOnlySpan<byte> requestHash, DateTimeOffset now)
    {
        if (!requestHash.SequenceEqual(RequestHash))
        {
            return IdempotencyDecision.Mismatch;
        }

        if (Status == IdempotencyStatus.Completed)
        {
            return IdempotencyDecision.Replay;
        }

        return now < LockedUntil ? IdempotencyDecision.InProgress : IdempotencyDecision.LeaseExpired;
    }

    public void Reclaim(TimeProvider timeProvider)
    {
        var now = UtcClock.Now(timeProvider);
        if (Status != IdempotencyStatus.InProgress || now < LockedUntil)
        {
            throw new InvalidOperationException("Only an in-progress record whose lease has expired can be reclaimed.");
        }

        ClaimToken = Guid.NewGuid();
        LockedUntil = now + Lease;
    }

    public void Complete(StoredResponse response, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (Status != IdempotencyStatus.InProgress)
        {
            throw new InvalidOperationException("The idempotency record is already completed.");
        }

        Status = IdempotencyStatus.Completed;
        ResponseStatusCode = response.StatusCode;
        ResponseContentType = response.ContentType;
        ResponseBody = response.Body;
        CompletedAt = UtcClock.Now(timeProvider);
    }
}