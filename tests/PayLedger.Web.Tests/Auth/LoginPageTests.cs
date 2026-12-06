using Microsoft.AspNetCore.Components;

using PayLedger.Web.Client.Auth;

namespace PayLedger.Web.Tests.Auth;

public class LoginPageTests
{
    [Fact]
    public void Return_url_keeps_the_path_and_query()
    {
        var url = LoginPage.Url(new At("https://localhost/accounts/42?x=1"), expired: true);

        Assert.Equal("/login?expired=true&returnUrl=%2Faccounts%2F42%3Fx%3D1", url);
    }

    [Theory]
    [InlineData("https://localhost//evil.example/x")]
    [InlineData("https://localhost/\\evil.example/x")]
    [InlineData("https://localhost///evil.example/x")]
    public void Return_url_is_always_a_path_on_this_site(string current)
    {
        var url = LoginPage.Url(new At(current), expired: false);

        var returnUrl = Uri.UnescapeDataString(url[(url.IndexOf("returnUrl=", StringComparison.Ordinal) + "returnUrl=".Length)..]);
        Assert.Equal("/evil.example/x", returnUrl);
    }

    private sealed class At : NavigationManager
    {
        public At(string uri) => Initialize("https://localhost/", uri);

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}