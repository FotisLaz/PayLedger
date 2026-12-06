using Bunit;
using Bunit.TestDoubles;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

using MudBlazor.Services;

using PayLedger.Web.Client.Api;
using PayLedger.Web.Client.Auth;
using PayLedger.Web.Client.History;
using PayLedger.Web.Client.Pages;

namespace PayLedger.Web.Tests.Components;

// The account page with a fake IHistoryClient, so it's tested the same whichever side it runs on.
public class AccountHistoryTests : BunitContext
{
    private static readonly Account Account = new(Guid.NewGuid(), "Alice EUR", "EUR", 97_500, 0, DateTimeOffset.UtcNow);

    private readonly FakeHistoryClient _history = new();
    private readonly FakeSessionExpiry _expiry = new();
    private readonly BunitAuthorizationContext _authorization;

    public AccountHistoryTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<IHistoryClient>(_history);
        Services.AddSingleton<ISessionExpiry>(_expiry);
        _authorization = AddAuthorization();
        _authorization.SetAuthorized("alice");
        _authorization.SetRoles("Customer");
        SetRendererInfo(new RendererInfo("Server", isInteractive: true));

        _history.Account = _ => Ok(Account);
        _history.History = (_, cursor, _) => cursor == "page-2"
            ? Ok(new HistoryPage([Entry(-500)], NextCursor: null))
            : Ok(new HistoryPage([Entry(-2_000), Entry(100_000)], NextCursor: "page-2"));
    }

    [Theory]
    [InlineData("Server")]
    [InlineData("WebAssembly")]
    public void First_page_shows_the_entries_with_next_enabled_and_previous_disabled(string renderer)
    {
        SetRendererInfo(new RendererInfo(renderer, isInteractive: true));

        var page = RenderPage();

        Assert.Equal(2, page.FindAll("tr.history-entry").Count);
        Assert.Contains("-20.00 EUR", page.Markup);
        Assert.Contains("1,000.00 EUR", page.Markup);
        Assert.False(Button(page, "Next").HasAttribute("disabled"));
        Assert.True(Button(page, "Previous").HasAttribute("disabled"));
        Assert.Equal([(Account.Id, null, AccountDetails.PageSize)], _history.HistoryCalls);
    }

    [Fact]
    public void Next_sends_the_cursor_and_previous_goes_back_to_the_first_page()
    {
        var page = RenderPage();

        Button(page, "Next").Click();
        page.WaitForAssertion(() => Assert.Contains("Page 2", page.Markup));
        Assert.Single(page.FindAll("tr.history-entry"));
        Assert.Equal("page-2", _history.HistoryCalls[1].Cursor);

        Button(page, "Previous").Click();
        page.WaitForAssertion(() => Assert.Contains("Page 1", page.Markup));
        Assert.Equal(2, page.FindAll("tr.history-entry").Count);
        Assert.Null(_history.HistoryCalls[2].Cursor);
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
    public void Unauthorized_history_ends_the_session()
    {
        _history.History = (_, _, _) => ApiResult<HistoryPage>.SessionEnded();

        Render<AccountDetails>(p => p.Add(c => c.Id, Account.Id));

        Assert.Equal(1, _expiry.Calls);
    }

    [Fact]
    public void Unauthorized_on_the_next_page_ends_the_session()
    {
        var page = RenderPage();
        _history.History = (_, _, _) => ApiResult<HistoryPage>.SessionEnded();

        Button(page, "Next").Click();

        page.WaitForAssertion(() => Assert.Equal(1, _expiry.Calls));
    }

    [Fact]
    public void Problem_shows_its_title_and_trace_id_and_no_history()
    {
        _history.Account = _ => new ApiResult<Account>(
            null, new ApiProblem(404, "Not Found", null, "0af7651916cd43dd8448eb211c80319c", new Dictionary<string, string[]>()), 404, false, null);

        var page = Render<AccountDetails>(p => p.Add(c => c.Id, Account.Id));

        page.WaitForAssertion(() => Assert.Contains("Not Found", page.Markup));
        Assert.Contains("0af7651916cd43dd8448eb211c80319c", page.Markup);
        Assert.Empty(page.FindAll("tr.history-entry"));
        Assert.Empty(_history.HistoryCalls);
    }

    [Fact]
    public void Failed_next_keeps_the_page_and_shows_the_problem()
    {
        var page = RenderPage();
        _history.History = (_, _, _) => new ApiResult<HistoryPage>(null, ApiProblem.Unavailable(), null, false, null);

        Button(page, "Next").Click();

        page.WaitForAssertion(() => Assert.Contains("The PayLedger API isn't answering.", page.Markup));
        Assert.Contains("Page 1", page.Markup);
        Assert.Equal(2, page.FindAll("tr.history-entry").Count);
    }

    [Fact]
    public void Dashboard_server_down_says_so()
    {
        _history.Account = _ => new ApiResult<Account>(null, ApiProblem.DashboardUnavailable(), null, false, null);

        var page = Render<AccountDetails>(p => p.Add(c => c.Id, Account.Id));

        page.WaitForAssertion(() => Assert.Contains("The dashboard server isn't answering.", page.Markup));
    }

    [Theory]
    [InlineData("Customer", true)]
    [InlineData("Admin", false)]
    public void Send_money_is_for_customers_only(string role, bool shown)
    {
        _authorization.SetRoles(role);

        var page = RenderPage();

        Assert.Equal(shown, page.Markup.Contains("Send money", StringComparison.Ordinal));
    }

    private IRenderedComponent<AccountDetails> RenderPage()
    {
        var page = Render<AccountDetails>(p => p.Add(c => c.Id, Account.Id));
        page.WaitForAssertion(() => Assert.Contains("Page 1", page.Markup));
        return page;
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<AccountDetails> page, string text) =>
        page.FindAll("button").Single(b => b.TextContent.Trim() == text);

    private static ApiResult<T> Ok<T>(T value) => new(value, null, 200, false, null);

    private static HistoryEntry Entry(long amount) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Transfer", amount, "EUR", DateTimeOffset.UtcNow);

    private sealed class FakeHistoryClient : IHistoryClient
    {
        public Func<Guid, ApiResult<Account>> Account { get; set; } = _ => throw new InvalidOperationException("No account set up.");

        public Func<Guid, string?, int, ApiResult<HistoryPage>> History { get; set; } = (_, _, _) => throw new InvalidOperationException("No history set up.");

        public List<(Guid AccountId, string? Cursor, int Limit)> HistoryCalls { get; } = [];

        public Task<ApiResult<Account>> GetAccountAsync(Guid accountId, CancellationToken cancellationToken) =>
            Task.FromResult(Account(accountId));

        public Task<ApiResult<HistoryPage>> GetHistoryAsync(Guid accountId, string? cursor, int limit, CancellationToken cancellationToken)
        {
            HistoryCalls.Add((accountId, cursor, limit));
            return Task.FromResult(History(accountId, cursor, limit));
        }
    }

    private sealed class FakeSessionExpiry : ISessionExpiry
    {
        public int Calls { get; private set; }

        public Task RedirectToLoginAsync()
        {
            Calls++;
            return Task.CompletedTask;
        }
    }
}