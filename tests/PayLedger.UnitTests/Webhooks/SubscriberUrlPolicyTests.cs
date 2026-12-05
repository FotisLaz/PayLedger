using PayLedger.Infrastructure.Webhooks;

namespace PayLedger.UnitTests.Webhooks;

public class SubscriberUrlPolicyTests
{
    private static readonly string[] NoAllowlist = [];

    [Theory]
    [InlineData("https://hooks.example.com/payledger")]
    [InlineData("https://hooks.example.com:8443/payledger?tenant=1")]
    [InlineData("https://93.184.215.14/hook")]
    [InlineData("https://[2606:4700:4700::1111]/hook")]
    public void Public_https_url_is_allowed(string url)
    {
        Assert.Null(SubscriberUrlPolicy.Check(new Uri(url), NoAllowlist));
    }

    [Theory]
    [InlineData("http://hooks.example.com/payledger")]
    [InlineData("http://93.184.215.14/hook")]
    public void Plain_http_is_rejected_by_default(string url)
    {
        Assert.Equal("The URL must use https.", SubscriberUrlPolicy.Check(new Uri(url), NoAllowlist));
    }

    [Theory]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://10.0.0.5/")]
    [InlineData("https://172.20.0.3/")]
    [InlineData("https://192.168.0.10/")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://100.64.1.1/")]
    [InlineData("https://0.0.0.0/")]
    [InlineData("https://[::1]/")]
    [InlineData("https://[fd00::1]/")]
    [InlineData("https://[fe80::1]/")]
    [InlineData("https://2130706433/")]
    public void Private_or_internal_address_is_rejected(string url)
    {
        Assert.NotNull(SubscriberUrlPolicy.Check(new Uri(url), NoAllowlist));
    }

    [Theory]
    [InlineData("https://[::ffff:127.0.0.1]/")]
    [InlineData("https://[::ffff:10.0.0.1]/")]
    [InlineData("https://[::ffff:169.254.169.254]/")]
    [InlineData("https://[::ffff:192.168.1.1]/")]
    public void IPv4_mapped_IPv6_private_address_is_rejected(string url)
    {
        Assert.Equal("The URL points to a private or internal address.", SubscriberUrlPolicy.Check(new Uri(url), NoAllowlist));
    }

    [Theory]
    [InlineData("https://localhost/")]
    [InlineData("https://LOCALHOST:8443/")]
    [InlineData("https://api.localhost/")]
    [InlineData("https://printer.local/")]
    [InlineData("https://metadata.google.internal/")]
    [InlineData("https://host.docker.internal/")]
    [InlineData("https://sql/")]
    [InlineData("https://fakeprovider:8080/subscriber")]
    public void Internal_host_name_is_rejected(string url)
    {
        Assert.Equal("The URL points to an internal host name.", SubscriberUrlPolicy.Check(new Uri(url), NoAllowlist));
    }

    [Theory]
    [InlineData("ftp://hooks.example.com/")]
    [InlineData("https://user:secret@hooks.example.com/")]
    [InlineData("https://hooks.example.com/#part")]
    public void Malformed_subscriber_url_is_rejected(string url)
    {
        Assert.StartsWith("The URL must be an absolute http or https URL", SubscriberUrlPolicy.Check(new Uri(url), NoAllowlist));
    }

    [Fact]
    public void Missing_url_is_rejected()
    {
        Assert.NotNull(SubscriberUrlPolicy.Check(null, NoAllowlist));
    }

    [Theory]
    [InlineData("http://fakeprovider:8080/subscriber", "fakeprovider")]
    [InlineData("http://FakeProvider:8080/subscriber", "fakeprovider")]
    [InlineData("http://localhost:5000/hook", "localhost")]
    [InlineData("http://127.0.0.1:5000/hook", "127.0.0.1")]
    [InlineData("http://[::1]:5000/hook", "::1")]
    public void Allowlisted_host_may_use_http_and_an_internal_address(string url, string allowed)
    {
        Assert.Null(SubscriberUrlPolicy.Check(new Uri(url), [allowed]));
    }

    [Fact]
    public void Allowlist_matches_the_whole_host_only()
    {
        Assert.NotNull(SubscriberUrlPolicy.Check(new Uri("http://fakeprovider.evil.example/"), ["fakeprovider"]));
        Assert.NotNull(SubscriberUrlPolicy.Check(new Uri("http://127.0.0.2/"), ["127.0.0.1"]));
    }
}