using PayLedger.Web.Api;
using PayLedger.Web.Tests.Support;
using PayLedger.Web.Transfers;

namespace PayLedger.Web.Tests.Transfers;

public class TransferKeyStoreTests
{
    private static readonly TransferRequest Request = new(Guid.NewGuid(), Guid.NewGuid(), 2500, "EUR");

    private readonly TestClock _clock = new();

    [Fact]
    public void Same_values_reuse_the_key_while_the_outcome_is_unknown()
    {
        var store = new TransferKeyStore(_clock);

        var first = store.KeyFor("session", Request);
        var retry = store.KeyFor("session", Request with { Currency = "EUR" });

        Assert.Equal(first, retry);
    }

    [Fact]
    public void Changed_amount_or_destination_gets_a_new_key()
    {
        var store = new TransferKeyStore(_clock);
        var first = store.KeyFor("session", Request);

        Assert.NotEqual(first, store.KeyFor("session", Request with { Amount = 2501 }));
        Assert.NotEqual(first, store.KeyFor("session", Request with { DestinationAccountId = Guid.NewGuid() }));
    }

    [Theory]
    [InlineData(201)]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(422)]
    public void Same_values_after_a_definite_answer_was_seen_get_a_new_key(int status)
    {
        var store = new TransferKeyStore(_clock);
        var first = store.KeyFor("session", Request);

        Assert.True(TransferKeyStore.IsDefinite(status));
        store.Settle("session", Request);

        Assert.NotEqual(first, store.KeyFor("session", Request));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(409)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public void Answers_that_say_retry_are_not_definite(int? status) =>
        Assert.False(TransferKeyStore.IsDefinite(status));

    [Fact]
    public void Key_expires_an_hour_after_it_was_made()
    {
        var store = new TransferKeyStore(_clock);
        var first = store.KeyFor("session", Request);

        _clock.Advance(TransferKeyStore.Lifetime - TimeSpan.FromSeconds(1));
        Assert.Equal(first, store.KeyFor("session", Request));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotEqual(first, store.KeyFor("session", Request));
    }

    [Fact]
    public void Sessions_get_their_own_keys()
    {
        var store = new TransferKeyStore(_clock);

        Assert.NotEqual(store.KeyFor("alice", Request), store.KeyFor("bob", Request));
    }
}