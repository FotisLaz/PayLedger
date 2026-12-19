using System.Net;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PayLedger.Web.Tests.Host;

public class LoginTests
{
    [Fact]
    public async Task Login_sets_an_http_only_secure_strict_session_cookie_and_redirects_to_the_return_url()
    {
        await using var web = new WebFactory();
        var token = web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        var browser = web.CreateBrowser();

        var response = await browser.LogInAsync("/login?returnUrl=%2Faccounts%2F42");

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("/accounts/42", Browser.PathOf(response.Headers.Location));
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("payledger.session=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(token, cookie, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://evil.example/x")]
    [InlineData("//evil.example/x")]
    [InlineData("/\\evil.example/x")]
    public async Task Login_with_an_off_site_return_url_lands_on_the_home_page(string returnUrl)
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        var browser = web.CreateBrowser();

        var response = await browser.LogInAsync($"/login?returnUrl={Uri.EscapeDataString(returnUrl)}");

        Assert.Equal("/", Browser.PathOf(response.Headers.Location));
    }

    [Fact]
    public async Task Login_post_without_the_antiforgery_token_is_rejected()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        var browser = web.CreateBrowser();

        var response = await browser.LogInAsync(withAntiforgeryToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(web.Api.CallsTo(ApiStubs.TokenPath));
    }

    [Fact]
    public async Task Wrong_password_shows_the_api_message_and_not_the_password()
    {
        await using var web = new WebFactory();
        web.Api.Answer(ApiStubs.TokenPath, ApiStubs.Json(401, new { status = 401, title = "Invalid user name or password." }));
        var browser = web.CreateBrowser();

        var response = await browser.LogInAsync();
        var html = await response.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Invalid user name or password.", html);
        Assert.DoesNotContain(Browser.Password, html);
        Assert.False(response.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith("payledger.session=", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Login_rate_limit_says_when_to_try_again()
    {
        await using var web = new WebFactory();
        web.Api.Answer(
            ApiStubs.TokenPath,
            ApiStubs.Json(429, new { status = 429, title = "Too many requests. Try again later." }).WithHeader("Retry-After", "42"));
        var browser = web.CreateBrowser();

        var html = await (await browser.LogInAsync()).ReadHtmlAsync();

        Assert.Contains("Too many sign-in attempts. Try again in 42 seconds.", html);
        Assert.Single(web.Api.CallsTo(ApiStubs.TokenPath));
    }

    [Fact]
    public async Task Login_with_the_api_down_says_so_without_a_stack_trace()
    {
        await using var web = new WebFactory();
        web.Api.Stop();
        var browser = web.CreateBrowser();

        var html = await (await browser.LogInAsync()).ReadHtmlAsync();

        Assert.Contains("The PayLedger API isn't answering.", html);
        Assert.DoesNotContain("Exception", html);
    }

    [Fact]
    public async Task Login_waits_for_the_api_only_as_long_as_the_login_timeout()
    {
        await using var web = new WebFactory();
        web.Api.Answer(ApiStubs.TokenPath, ApiStubs.Json(200, new { }).WithDelay(TimeSpan.FromSeconds(20)));
        await using var host = web.WithWebHostBuilder(b => b.UseSetting("Api:LoginTimeout", "00:00:01"));
        using var browser = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        var login = browser.LogInAsync();

        // Well under both the stub's 20 seconds and the default timeout of 10.
        var html = await (await login.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken)).ReadHtmlAsync();
        Assert.Contains("The PayLedger API isn't answering.", html);
    }

    [Fact]
    public async Task Login_page_says_the_first_sign_in_can_be_slow_where_the_database_can_pause()
    {
        await using var web = new WebFactory();
        await using var host = web.WithWebHostBuilder(b => b.UseSetting("Api:LoginTimeout", "00:03:00"));
        using var browser = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        var html = await browser.GetHtmlAsync("/login");

        Assert.Contains("The first sign-in after a quiet period can take up to 3 minutes", html);
        Assert.Contains("reload the page", html);
    }

    [Fact]
    public async Task Login_page_has_no_slow_sign_in_note_with_the_default_timeout()
    {
        await using var web = new WebFactory();
        var browser = web.CreateBrowser();

        var html = await browser.GetHtmlAsync("/login");

        Assert.Contains("Sign in", html);
        Assert.DoesNotContain("quiet period", html);
    }

    [Fact]
    public async Task Login_shows_that_the_database_is_unavailable()
    {
        await using var web = new WebFactory();
        web.Api.Answer(ApiStubs.TokenPath, ApiStubs.Json(503, new
        {
            status = 503,
            title = "The database isn't available right now.",
            detail = "The database's free allowance for this month is used up. It's back on the 1st of next month.",
        }));
        var browser = web.CreateBrowser();

        var html = await (await browser.LogInAsync()).ReadHtmlAsync();

        Assert.Contains("The database isn't available right now.", html);
        Assert.Contains("It's back on the 1st of next month.", html);
    }
}