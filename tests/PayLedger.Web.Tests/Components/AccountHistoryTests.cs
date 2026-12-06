using System.Net;

using Bunit;

using PayLedger.Web.Api;
using PayLedger.Web.Client.Api;
using PayLedger.Web.Components.Pages;
using PayLedger.Web.Tests.Support;

namespace PayLedger.Web.Tests.Components;

public class AccountHistoryTests : DashboardContext
{
    private static readonly Account Account = new(Guid.NewGuid(), "Alice EUR", "EUR", 97_500, 0, DateTimeOffset.UtcNow);

    private HttpStatusCode _historyStatus = HttpStatusCode.OK;

    public AccountHistoryTests()
    {
        Api.Respond = request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            if (path == $"/api/v1/accounts/{Account.Id}")
            {
                return Task.FromResult(StubApi.Json(HttpStatusCode.OK, Account));
            }

            if (_historyStatus != HttpStatusCode.OK)
            {
                return Task.FromResult(new HttpResponseMessage(_historyStatus));
            }

            return Task.FromResult(query.Contains("cursor=page-2", StringComparison.Ordinal)
                ? StubApi.Json(HttpStatusCode.OK, new HistoryPage([Entry(-500)], NextCursor: null))
                : StubApi.Json(HttpStatusCode.OK, new HistoryPage([Entry(-2_000), Entry(100_000)], NextCursor: "page-2")));
        };
    }

    [Fact]
    public void First_page_shows_the_entries_with_next_enabled_and_previous_disabled()
    {
        var page = RenderPage();

        Assert.Equal(2, page.FindAll("tr.history-entry").Count);
        Assert.Contains("-20.00 EUR", page.Markup);
        Assert.Contains("1,000.00 EUR", page.Markup);
        Assert.False(Button(page, "Next").HasAttribute("disabled"));
        Assert.True(Button(page, "Previous").HasAttribute("disabled"));
        Assert.EndsWith($"/history?limit={AccountDetails.PageSize}", HistoryRequests()[0]);
    }

    [Fact]
    public void Next_sends_the_cursor_and_previous_goes_back_to_the_first_page()
    {
        var page = RenderPage();

        Button(page, "Next").Click();
        page.WaitForAssertion(() => Assert.Contains("Page 2", page.Markup));
        Assert.Single(page.FindAll("tr.history-entry"));
        Assert.EndsWith("cursor=page-2", HistoryRequests()[1]);

        Button(page, "Previous").Click();
        page.WaitForAssertion(() => Assert.Contains("Page 1", page.Markup));
        Assert.Equal(2, page.FindAll("tr.history-entry").Count);
        Assert.DoesNotContain("cursor=", HistoryRequests()[2]);
    }

    [Fact]
    public void Next_is_disabled_on_the_last_page()
    {
        var page = RenderPage();

        Button(page, "Next").Click();

        page.WaitForAssertion(() => Assert.True(Button(page, "Next").HasAttribute("disabled")));
        Assert.False(Button(page, "Previous").HasAttribute("disabled"));
    }

    [Fact]
    public void Unauthorized_history_sends_the_user_to_login()
    {
        _historyStatus = HttpStatusCode.Unauthorized;

        var page = Render<AccountDetails>(p => p.Add(c => c.Id, Account.Id));

        page.WaitForAssertion(() => Assert.Contains("/login?expired=true&returnUrl=", CurrentUri));
    }

    [Fact]
    public void Token_never_appears_in_the_rendered_markup()
    {
        var page = RenderPage();

        Assert.All(Api.Sent, request => Assert.Equal($"Bearer {Token}", request.Authorization));
        Assert.DoesNotContain(Token, page.Markup);
    }

    private IRenderedComponent<AccountDetails> RenderPage()
    {
        var page = Render<AccountDetails>(p => p.Add(c => c.Id, Account.Id));
        page.WaitForAssertion(() => Assert.Contains("Page 1", page.Markup));
        return page;
    }

    private List<string> HistoryRequests() =>
        [.. Api.Sent.Select(r => r.PathAndQuery).Where(p => p.Contains("/history", StringComparison.Ordinal))];

    private static HistoryEntry Entry(long amount) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Transfer", amount, "EUR", DateTimeOffset.UtcNow);
}