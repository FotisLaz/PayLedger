using System.Net;

namespace PayLedger.Web.Tests.Host;

public class SessionTests
{
    [Fact]
    public async Task Anonymous_user_is_sent_to_login()
    {
        await using var web = new WebFactory();
        var browser = web.CreateBrowser();

        var response = await browser.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("/login?returnUrl=%2F", Browser.PathOf(response.Headers.Location));
    }

    [Fact]
    public async Task Api_401_sends_the_user_to_login_with_a_message_and_ends_the_session()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.Answer(ApiStubs.AccountsPath, ApiStubs.Json(401, new { status = 401, title = "Unauthorized" }));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var page = await browser.GetAsync("/", TestContext.Current.CancellationToken);
        var again = await browser.GetAsync("/", TestContext.Current.CancellationToken);
        var login = await browser.GetHtmlAsync(Browser.PathOf(page.Headers.Location));

        Assert.Equal(HttpStatusCode.Found, page.StatusCode);
        Assert.StartsWith("/login?expired=true&returnUrl=%2F", Browser.PathOf(page.Headers.Location));
        Assert.Equal(HttpStatusCode.Found, again.StatusCode);
        Assert.StartsWith("/login?", Browser.PathOf(again.Headers.Location));
        Assert.Single(web.Api.CallsTo(ApiStubs.AccountsPath));
        Assert.Contains("Your session has expired. Sign in again.", login);
    }

    [Fact]
    public async Task Session_past_the_token_expiry_sends_the_user_to_login_with_a_message()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubAccounts();
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        web.Clock.Advance(TimeSpan.FromHours(1));
        var response = await browser.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("/login?returnUrl=%2F&expired=true", Browser.PathOf(response.Headers.Location));
        Assert.Empty(web.Api.CallsTo(ApiStubs.AccountsPath));
    }

    [Fact]
    public async Task Signing_out_makes_a_copied_cookie_useless()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubAccounts();
        var browser = web.CreateBrowser();
        var login = await browser.LogInAsync();
        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("payledger.session=", StringComparison.Ordinal)).Split(';')[0];
        var home = await browser.GetHtmlAsync("/");

        var logout = await browser.PostAsync(
            "/auth/logout",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.AntiforgeryToken(home) }),
            TestContext.Current.CancellationToken);

        using var copied = new HttpRequestMessage(HttpMethod.Get, "/");
        copied.Headers.Add("Cookie", cookie);
        var replay = await web.CreateBrowser().SendAsync(copied, TestContext.Current.CancellationToken);

        Assert.Equal("/login", Browser.PathOf(logout.Headers.Location));
        Assert.Equal(HttpStatusCode.Found, replay.StatusCode);
        Assert.StartsWith("/login?", Browser.PathOf(replay.Headers.Location));
    }
}