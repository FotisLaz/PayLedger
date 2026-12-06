using Bunit;
using Bunit.TestDoubles;

using Microsoft.Extensions.DependencyInjection;

using PayLedger.Web.Client.Auth;

namespace PayLedger.Web.Tests.Auth;

public class BrowserSessionExpiryTests : BunitContext
{
    // The WebAssembly side of a 401 from the BFF: a full reload, because the login page is rendered on the server.
    [Fact]
    public async Task Reloads_into_the_login_page_with_the_current_page_as_return_url()
    {
        var navigation = Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo("accounts/42");

        await new BrowserSessionExpiry(navigation).RedirectToLoginAsync();

        Assert.EndsWith("/login?expired=true&returnUrl=%2Faccounts%2F42", navigation.Uri);
        Assert.True(navigation.History.First().Options.ForceLoad);
    }
}