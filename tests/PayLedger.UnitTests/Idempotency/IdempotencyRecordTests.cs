using PayLedger.Core.Idempotency;
using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Idempotency;

public class IdempotencyRecordTests
{
    private static readonly DateTimeOffset Now = FixedTimeProvider.DefaultNow;
    private static readonly byte[] Hash = [.. Enumerable.Repeat((byte)1, IdempotencyRecord.RequestHashLength)];
    private static readonly byte[] OtherHash = [.. Enumerable.Repeat((byte)2, IdempotencyRecord.RequestHashLength)];
    private static readonly StoredResponse Created = new(201, "application/json", """{"id":1}""");

    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void A_new_claim_is_in_progress_with_a_lease()
    {
        var record = Claim();

        Assert.Equal(IdempotencyStatus.InProgress, record.Status);
        Assert.Equal(Now + IdempotencyRecord.Lease, record.LockedUntil);
        Assert.NotEqual(Guid.Empty, record.ClaimToken);
        Assert.Null(record.Response);
    }

    [Fact]
    public void Same_request_within_the_lease_is_in_progress()
    {
        var record = Claim();

        Assert.Equal(IdempotencyDecision.InProgress, record.Evaluate(Hash, Now + IdempotencyRecord.Lease - TimeSpan.FromTicks(1)));
    }

    [Fact]
    public void Same_request_after_the_lease_has_expired_can_take_over()
    {
        var record = Claim();

        Assert.Equal(IdempotencyDecision.LeaseExpired, record.Evaluate(Hash, Now + IdempotencyRecord.Lease));
    }

    [Fact]
    public void Same_request_after_completion_is_a_replay_of_the_stored_response()
    {
        var record = Claim();

        record.Complete(Created, _time);

        Assert.Equal(IdempotencyDecision.Replay, record.Evaluate(Hash, Now));
        Assert.Equal(IdempotencyDecision.Replay, record.Evaluate(Hash, Now + TimeSpan.FromDays(1)));
        Assert.Equal(Created, record.Response);
        Assert.Equal(Now, record.CompletedAt);
    }

    [Fact]
    public void A_different_request_with_the_same_key_is_a_mismatch_in_progress_or_completed()
    {
        var record = Claim();

        Assert.Equal(IdempotencyDecision.Mismatch, record.Evaluate(OtherHash, Now));
        record.Complete(Created, _time);
        Assert.Equal(IdempotencyDecision.Mismatch, record.Evaluate(OtherHash, Now));
    }

    [Fact]
    public void Completing_twice_throws()
    {
        var record = Claim();
        record.Complete(Created, _time);

        Assert.Throws<InvalidOperationException>(() => record.Complete(Created, _time));
    }

    [Fact]
    public void Reclaim_after_the_lease_expired_issues_a_new_token_and_lease()
    {
        var record = Claim();
        var oldToken = record.ClaimToken;
        var later = new FixedTimeProvider(Now + IdempotencyRecord.Lease);

        record.Reclaim(later);

        Assert.NotEqual(oldToken, record.ClaimToken);
        Assert.Equal(Now + (2 * IdempotencyRecord.Lease), record.LockedUntil);
    }

    [Fact]
    public void Reclaim_within_the_lease_or_after_completion_throws()
    {
        var record = Claim();

        Assert.Throws<InvalidOperationException>(() => record.Reclaim(_time));
        record.Complete(Created, _time);
        Assert.Throws<InvalidOperationException>(() => record.Reclaim(new FixedTimeProvider(Now + TimeSpan.FromDays(1))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("café")]
    public void Claim_rejects_an_invalid_key(string key)
    {
        Assert.Throws<ArgumentException>(() => IdempotencyRecord.Claim(Guid.NewGuid(), key, Hash, _time));
    }

    [Fact]
    public void Claim_rejects_a_key_longer_than_the_maximum()
    {
        var key = new string('k', IdempotencyRecord.MaxKeyLength + 1);

        Assert.Throws<ArgumentException>(() => IdempotencyRecord.Claim(Guid.NewGuid(), key, Hash, _time));
    }

    [Fact]
    public void Claim_rejects_a_hash_of_the_wrong_length()
    {
        Assert.Throws<ArgumentException>(() => IdempotencyRecord.Claim(Guid.NewGuid(), "key-1", [1, 2, 3], _time));
    }

    private IdempotencyRecord Claim() => IdempotencyRecord.Claim(Guid.NewGuid(), "key-1", Hash, _time);
}