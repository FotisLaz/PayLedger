using System.Collections.Concurrent;

namespace FakeProvider;

public sealed record ChargeRequest(long Amount, string Currency, string Reference);

public sealed record ChargeResponse(string Id, string Status);

// How a charge looks from GET /charges: pending until it settles, then succeeded or failed.
public sealed record ChargeView(
    string Id, string Reference, long Amount, string Currency, string Status, string? FailureReason, DateTimeOffset CreatedAt);

public sealed record ChargeList(IReadOnlyList<ChargeView> Data, bool HasMore);

// The outcome is decided when the charge is made, so a lookup and the webhook always agree.
public sealed record Charge(string Id, ChargeRequest Request, DateTimeOffset CreatedAt, DateTimeOffset SettlesAt, string? DeclineReason)
{
    public ChargeView ViewAt(DateTimeOffset now)
    {
        var status = now < SettlesAt ? "pending" : DeclineReason is null ? "succeeded" : "failed";
        return new ChargeView(
            Id, Request.Reference, Request.Amount, Request.Currency, status, status == "failed" ? DeclineReason : null, CreatedAt);
    }
}

// Charges live in memory, one per reference (the caller's deposit id). Restarting the provider forgets them.
public sealed class ChargeStore
{
    private readonly ConcurrentDictionary<string, Charge> _charges = new(StringComparer.Ordinal);

    // One atomic GetOrAdd per reference, so two concurrent requests for the same deposit end up with the same charge,
    // whatever Idempotency-Key they send. The caller knows it created the charge when it gets its own candidate back.
    public Charge GetOrAdd(Charge candidate) => _charges.GetOrAdd(candidate.Request.Reference, candidate);

    public Charge? FindByReference(string reference) => _charges.GetValueOrDefault(reference);

    public Charge? FindById(string id) => _charges.Values.FirstOrDefault(c => c.Id == id);

    // Charges created in [from, to), oldest first, after the given charge. One more than the limit is read to know
    // whether there is a next page.
    public (IReadOnlyList<Charge> Page, bool HasMore) List(DateTimeOffset from, DateTimeOffset to, Charge? startingAfter, int limit)
    {
        var page = _charges.Values
            .Where(c => c.CreatedAt >= from && c.CreatedAt < to)
            .Where(c => startingAfter is null
                || c.CreatedAt > startingAfter.CreatedAt
                || (c.CreatedAt == startingAfter.CreatedAt && string.CompareOrdinal(c.Id, startingAfter.Id) > 0))
            .OrderBy(c => c.CreatedAt)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .Take(limit + 1)
            .ToList();

        return page.Count > limit ? (page[..limit], true) : (page, false);
    }
}