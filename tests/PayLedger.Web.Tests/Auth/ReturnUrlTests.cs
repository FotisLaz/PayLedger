using PayLedger.Web.Client.Auth;

namespace PayLedger.Web.Tests.Auth;

public class ReturnUrlTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/accounts/3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData("/transfers/new?from=abc")]
    public void Local_path_is_kept(string url) => Assert.Equal(url, ReturnUrl.Sanitize(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example/")]
    [InlineData("accounts")]
    [InlineData("/\r\nSet-Cookie: x")]
    public void Anything_else_goes_home(string? url) => Assert.Equal("/", ReturnUrl.Sanitize(url));
}