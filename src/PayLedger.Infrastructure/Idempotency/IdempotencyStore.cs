using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using PayLedger.Core.Idempotency;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.Idempotency;

public sealed class IdempotencyStore(PayLedgerDbContext db, TimeProvider timeProvider, ILogger<IdempotencyStore> logger)
{
    // The claim commits on its own, before the work starts, so a concurrent request with the same key sees it and gets a 409.
    public async Task<IdempotencyBegin> BeginAsync(Guid userId, string key, byte[] requestHash, CancellationToken cancellationToken)
    {
        var claim = IdempotencyRecord.Claim(userId, key, requestHash, timeProvider);
        db.IdempotencyRecords.Add(claim);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new IdempotencyBegin.Claimed(claim);
        }
        catch (DbUpdateException ex) when (SqlErrors.IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear();
        }

        var existing = await db.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(r => r.UserId == userId && r.Key == key, cancellationToken);

        // Released between our insert and this read: the other request failed and the client may retry.
        if (existing is null)
        {
            return new IdempotencyBegin.InProgress();
        }

        // The insert committed, but the connection dropped before the answer, and running it again hit our own row.
        if (existing.ClaimToken == claim.ClaimToken)
        {
            return new IdempotencyBegin.Claimed(existing);
        }

        return existing.Evaluate(requestHash, timeProvider.GetUtcNow()) switch
        {
            IdempotencyDecision.Replay => new IdempotencyBegin.Replay(existing.Response!),
            IdempotencyDecision.Mismatch => new IdempotencyBegin.Mismatch(),
            IdempotencyDecision.InProgress => new IdempotencyBegin.InProgress(),
            IdempotencyDecision.LeaseExpired => await ReclaimAsync(existing, cancellationToken),
            var decision => throw new InvalidOperationException($"Unknown idempotency decision {decision}."),
        };
    }

    // Tracked, so the caller can complete it in the same SaveChanges as its work. Null when another request took the
    // claim over. Already completed when this same claim committed and the connection dropped before the answer: the
    // caller must then return the stored response instead of doing the work again.
    public Task<IdempotencyRecord?> FindClaimAsync(IdempotencyRecord claim, CancellationToken cancellationToken) =>
        db.IdempotencyRecords.SingleOrDefaultAsync(
            r => r.UserId == claim.UserId && r.Key == claim.Key && r.ClaimToken == claim.ClaimToken,
            cancellationToken);

    // Best effort and never cancelled by the caller: if this fails too, the claim expires after its lease.
    public async Task TryReleaseAsync(IdempotencyRecord claim)
    {
        try
        {
            await db.IdempotencyRecords
                .Where(r => r.UserId == claim.UserId
                    && r.Key == claim.Key
                    && r.ClaimToken == claim.ClaimToken
                    && r.Status == IdempotencyStatus.InProgress)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception ex) when (SqlErrors.ErrorNumber(ex) is { } sqlError)
        {
            logger.LogWarning(
                "Could not release an idempotency claim because of {ErrorType} (SQL error {SqlError}); it expires after its lease",
                ex.GetType().Name,
                sqlError);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not release an idempotency claim; it expires after its lease");
        }
    }

    private async Task<IdempotencyBegin> ReclaimAsync(IdempotencyRecord expired, CancellationToken cancellationToken)
    {
        var previousToken = expired.ClaimToken;
        expired.Reclaim(timeProvider);

        // Our own new token counts too: it's there when the update committed and the connection dropped before the answer.
        var updated = await db.IdempotencyRecords
            .Where(r => r.UserId == expired.UserId
                && r.Key == expired.Key
                && (r.ClaimToken == previousToken || r.ClaimToken == expired.ClaimToken)
                && r.Status == IdempotencyStatus.InProgress)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.ClaimToken, expired.ClaimToken).SetProperty(r => r.LockedUntil, expired.LockedUntil),
                cancellationToken);

        return updated == 1 ? new IdempotencyBegin.Claimed(expired) : new IdempotencyBegin.InProgress();
    }
}