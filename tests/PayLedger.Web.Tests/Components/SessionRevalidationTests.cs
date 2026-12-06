using System.Net;

using Bunit;
using Bunit.TestDoubles;

using Microsoft.Extensions.DependencyInjection;

using PayLedger.Web.Api;
using PayLedger.Web.Client.Api;
using PayLedger.Web.Components.Pages;
using PayLedger.Web.Tests.Support;

namespace PayLedger.Web.Tests.Components;

public class SessionRevalidationTests : DashboardContext
{
    public SessionRevalidationTests()
    {
        var account = new Account(Guid.NewGuid(), "Alice EUR", "EUR", 100_000, 0, DateTimeOffset.UtcNow);
        Api.Respond = _ => Task.FromResult(StubApi.Json(HttpStatusCode.OK, new { items = new[] { account }, nextCursor = (string?)null }));
    }

    // What the revalidating provider does when it finds the session expired or signed out: the user turns anonymous.
    [Fact]
    public void Open_page_whose_session_turns_anonymous_reloads_into_the_login_page()
    {
        var navigation = Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo("accounts");
        var page = Render<Accounts>();
        page.WaitForAssertion(() => Assert.Contains("Alice EUR", page.Markup));

        Authorization.SetNotAuthorized();

        page.WaitForAssertion(() => Assert.EndsWith("/login?expired=true&returnUrl=%2Faccounts", navigation.Uri));
        Assert.True(navigation.History.First().Options.ForceLoad);
    }
}