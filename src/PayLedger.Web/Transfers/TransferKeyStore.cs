using System.Collections.Concurrent;

using PayLedger.Web.Api;

namespace PayLedger.Web.Transfers;

// One Idempotency-Key per submission. The same values in the same session get the same key until the user has seen
// a definite answer, so a double click, a timeout, a reconnect or a reload after a lost circuit can't move money twice.
// Kept per session rather than per circuit, so it outlives the circuit that sent the request.
public sealed class TransferKeyStore(TimeProvider timeProvider)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<(string SessionId, TransferRequest Request), Entry> _entries = new();

    public string KeyFor(string sessionId, TransferRequest request)
    {
        var now = timeProvider.GetUtcNow();
        RemoveExpired(now);

        return _entries.AddOrUpdate(
            (sessionId, request),
            _ => NewEntry(now),
            (_, existing) => existing.ExpiresAt > now ? existing : NewEntry(now)).Key;
    }

    // Called once the user has seen a definite answer. Sending the same values again is then a new transfer.
    public void Settle(string sessionId, TransferRequest request) => _entries.TryRemove((sessionId, request), out _);

    // 201, 400, 404 and 422 are final for the key: the API stores them or never took a claim for a bad request. No
    // answer, 5xx, 409 (in progress or busy) and 429 (rejected before a claim) all mean "retry with the same key".
    public static bool IsDefinite(int? statusCode) => statusCode is 201 or 400 or 404 or 422;

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var (key, entry) in _entries)
        {
            if (entry.ExpiresAt <= now)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    private Entry NewEntry(DateTimeOffset now) => new(Guid.NewGuid().ToString(), now + Lifetime);

    private sealed record Entry(string Key, DateTimeOffset ExpiresAt);
}