using System.Net;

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
}