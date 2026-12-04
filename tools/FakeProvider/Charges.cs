using System.Collections.Concurrent;

namespace FakeProvider;

public sealed record ChargeRequest(long Amount, string Currency, string Reference);

public sealed record ChargeResponse(string Id, string Status);

public sealed record Charge(string Id, ChargeRequest Request, DateTimeOffset CreatedAt);

// Charges live in memory, keyed by the caller's Idempotency-Key. Restarting the provider forgets them.
public sealed class ChargeStore
{
    private readonly ConcurrentDictionary<string, Charge> _charges = new(StringComparer.Ordinal);

    // One atomic GetOrAdd per key, so two concurrent requests with the same key end up with the same charge.
    // The caller knows it created the charge when it gets its own candidate back.
    public Charge GetOrAdd(string idempotencyKey, Charge candidate) => _charges.GetOrAdd(idempotencyKey, candidate);
}