using PayLedger.Core.Webhooks;
using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Outbox;

public class WebhookSubscriptionTests
{
    private const string Secret = "a-subscriber-secret-of-32-characters!";

    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void New_subscription_is_active()
    {
        var subscription = WebhookSubscription.Create(new Uri("https://hooks.example.com/payledger"), Secret, _time);

        Assert.True(subscription.IsActive);
        Assert.Equal("https://hooks.example.com/payledger", subscription.Url);
        Assert.Equal(FixedTimeProvider.DefaultNow, subscription.CreatedAt);
        Assert.Null(subscription.DeactivatedAt);
    }

    [Theory]
    [InlineData("ftp://hooks.example.com/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://user:pass@hooks.example.com/")]
    [InlineData("https://hooks.example.com/#fragment")]
    public void Subscription_rejects_a_url_that_is_not_plain_http_or_https(string url)
    {
        Assert.Throws<ArgumentException>(() => WebhookSubscription.Create(new Uri(url), Secret, _time));
    }

    [Fact]
    public void Subscription_rejects_a_relative_url()
    {
        Assert.Throws<ArgumentException>(() => WebhookSubscription.Create(new Uri("/hooks", UriKind.Relative), Secret, _time));
    }

    [Fact]
    public void Subscription_rejects_a_url_longer_than_the_limit()
    {
        var url = new Uri("https://hooks.example.com/" + new string('a', WebhookSubscription.MaxUrlLength));

        Assert.Throws<ArgumentException>(() => WebhookSubscription.Create(url, Secret, _time));
    }

    [Theory]
    [InlineData("too-short")]
    [InlineData("                                  ")]
    public void Subscription_rejects_a_weak_secret(string secret)
    {
        Assert.Throws<ArgumentException>(() => WebhookSubscription.Create(new Uri("https://hooks.example.com/"), secret, _time));
    }

    [Fact]
    public void Replaced_secret_follows_the_same_rules()
    {
        var subscription = WebhookSubscription.Create(new Uri("https://hooks.example.com/"), Secret, _time);

        subscription.ReplaceSecret("another-subscriber-secret-of-38-chars!");

        Assert.Equal("another-subscriber-secret-of-38-chars!", subscription.Secret);
        Assert.Throws<ArgumentException>(() => subscription.ReplaceSecret("too-short"));
    }

    [Fact]
    public void Generated_secrets_are_long_enough_and_different()
    {
        var first = WebhookSubscription.GenerateSecret();
        var second = WebhookSubscription.GenerateSecret();

        Assert.InRange(first.Length, WebhookSubscription.MinSecretLength, WebhookSubscription.MaxSecretLength);
        Assert.NotEqual(first, second);
        Assert.All(first, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
    }

    [Fact]
    public void Deactivating_twice_keeps_the_first_time()
    {
        var time = new ManualTimeProvider();
        var subscription = WebhookSubscription.Create(new Uri("https://hooks.example.com/"), Secret, time);
        subscription.Deactivate(time);
        var deactivatedAt = subscription.DeactivatedAt;
        time.Advance(TimeSpan.FromMinutes(1));

        subscription.Deactivate(time);

        Assert.False(subscription.IsActive);
        Assert.Equal(deactivatedAt, subscription.DeactivatedAt);
    }
}