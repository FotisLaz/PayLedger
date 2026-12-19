using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PayLedger.Web.Tests.Host;

// Prerendered pages: what a browser receives before the circuit starts.
public partial class PageTests
{
    [Fact]
    public async Task Accounts_page_lists_the_accounts_and_the_token_is_in_no_html_or_log_line()
    {
        await using var web = new WebFactory();
        var token = web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubAccounts();
        var browser = web.CreateBrowser();

        var login = await browser.LogInAsync();
        var loginHtml = await login.ReadHtmlAsync();
        var html = await browser.GetHtmlAsync("/");

        Assert.Contains("Alice EUR", html);
        Assert.Contains("1,000.00 EUR", html);
        Assert.Contains(ApiStubs.AliceEur.ToString(), html);
        Assert.DoesNotContain(token, html, StringComparison.Ordinal);
        Assert.DoesNotContain(token, loginHtml, StringComparison.Ordinal);
        Assert.DoesNotContain(web.Logs.Messages, m => m.Contains(token, StringComparison.Ordinal));
        Assert.DoesNotContain(web.Logs.Messages, m => m.Contains(Browser.Password, StringComparison.Ordinal));

        var call = Assert.Single(web.Api.CallsTo(ApiStubs.AccountsPath));
        Assert.Equal($"Bearer {token}", call.RequestMessage!.Headers!["Authorization"].Single());
    }

    [Fact]
    public async Task Customer_is_kept_out_of_the_reconciliation_page_without_calling_the_api()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var response = await browser.GetAsync("/admin/reconciliation", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.StartsWith("/access-denied", Browser.PathOf(response.Headers.Location));
        Assert.Empty(web.Api.CallsTo(ApiStubs.ReconciliationPath));
    }

    [Fact]
    public async Task Admin_sees_the_reconciliation_report()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Admin", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.Answer(ApiStubs.ReconciliationPath, ApiStubs.Json(200, new
        {
            checkedAt = DateTimeOffset.UtcNow,
            accountsChecked = 6,
            transactionsChecked = 4,
            accountMismatchCount = 0,
            accountMismatches = Array.Empty<object>(),
            unbalancedTransactionCount = 0,
            unbalancedTransactions = Array.Empty<object>(),
            isBalanced = true,
        }));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var html = await browser.GetHtmlAsync("/admin/reconciliation");

        Assert.Contains("Balanced.", html);
        Assert.Contains("Checked 6 accounts and 4 transactions", html);
    }

    [Fact]
    public async Task Api_down_shows_that_it_is_not_answering_with_a_trace_id_and_no_stack_trace()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();
        web.Api.Stop();

        var response = await browser.GetAsync("/", TestContext.Current.CancellationToken);
        var html = await response.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The PayLedger API isn't answering.", html);
        Assert.Matches("Trace id: <code>[0-9a-f]{32}</code>", html);
        Assert.DoesNotContain("Exception", html);
    }

    [Fact]
    public async Task Slow_api_shows_that_it_is_not_answering()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.Answer(ApiStubs.AccountsPath, ApiStubs.Json(200, new { items = Array.Empty<object>() }).WithDelay(TimeSpan.FromSeconds(5)));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var html = await browser.GetHtmlAsync("/");

        Assert.Contains("The PayLedger API isn't answering.", html);
    }

    // The API and its database were asleep while the dashboard stayed awake. The first click runs out of time, and once
    // they are up again the next one works.
    [Fact]
    public async Task Api_that_wakes_up_after_the_first_click_answers_the_next_one()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.Answer(ApiStubs.AccountsPath, ApiStubs.Json(200, new { items = Array.Empty<object>() }).WithDelay(TimeSpan.FromSeconds(5)));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var asleep = await browser.GetHtmlAsync("/");
        web.Api.ResetMappings();
        web.Api.StubAccounts();
        var awake = await browser.GetHtmlAsync("/");

        Assert.Contains("The PayLedger API isn't answering.", asleep);
        Assert.Contains("Alice EUR", awake);
        Assert.DoesNotContain("isn't answering", awake);
    }

    [Fact]
    public async Task Api_problem_shows_its_title_and_trace_id()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.Answer(
            "/api/v1/accounts/3f2504e0-4f89-11d3-9a0c-0305e82c3301",
            ApiStubs.Json(404, new { status = 404, title = "Not Found", traceId = "0af7651916cd43dd8448eb211c80319c" }));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var html = await browser.GetHtmlAsync("/accounts/3f2504e0-4f89-11d3-9a0c-0305e82c3301");

        Assert.Contains("Not Found", html);
        Assert.Contains("Trace id: <code>0af7651916cd43dd8448eb211c80319c</code>", html);
    }

    [Fact]
    public async Task History_page_sends_only_the_name_and_role_claims_to_WebAssembly()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubAccount(ApiStubs.AliceEur);
        web.Api.StubHistory(ApiStubs.AliceEur);
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var html = await browser.GetStringAsync($"/accounts/{ApiStubs.AliceEur}", TestContext.Current.CancellationToken);

        var claims = WebAssemblyState(html).Values
            .Select(value => JsonDocument.Parse(value).RootElement)
            .Where(state => state.ValueKind == JsonValueKind.Object && state.TryGetProperty("claims", out _))
            .SelectMany(state => state.GetProperty("claims").EnumerateArray())
            .Select(claim => $"{claim.GetProperty("type").GetString()}={claim.GetProperty("value").GetString()}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(["name=alice", "role=Customer"], claims);
    }

    [Fact]
    public async Task History_page_carries_the_first_page_to_WebAssembly()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubAccount(ApiStubs.AliceEur);
        web.Api.StubHistory(ApiStubs.AliceEur);
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var html = await browser.GetStringAsync($"/accounts/{ApiStubs.AliceEur}", TestContext.Current.CancellationToken);

        var state = string.Join('\n', WebAssemblyState(html).Values);
        Assert.Contains("\"name\":\"Alice EUR\"", state, StringComparison.Ordinal);
        Assert.Contains("\"amount\":-2500", state, StringComparison.Ordinal);
        Assert.Contains("\"nextCursor\":\"page-2\"", state, StringComparison.Ordinal);
    }

    [Fact]
    public async Task History_page_html_and_its_WebAssembly_state_have_no_token()
    {
        await using var web = new WebFactory();
        var token = web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubAccount(ApiStubs.AliceEur);
        web.Api.StubHistory(ApiStubs.AliceEur);
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var html = await browser.GetStringAsync($"/accounts/{ApiStubs.AliceEur}", TestContext.Current.CancellationToken);

        Assert.Contains("Alice EUR", html, StringComparison.Ordinal);
        Assert.DoesNotContain(token, html, StringComparison.Ordinal);
        Assert.All(WebAssemblyState(html).Values, value => Assert.DoesNotContain(token, value, StringComparison.Ordinal));
        Assert.Equal($"Bearer {token}", web.Api.CallsTo(ApiStubs.HistoryPath(ApiStubs.AliceEur)).Single().RequestMessage!.Headers!["Authorization"].Single());
    }

    // The BFF's no-store and ProblemDetails status pages are for /bff only.
    [Fact]
    public async Task Missing_page_outside_the_bff_still_gets_the_html_status_page()
    {
        await using var web = new WebFactory();
        var browser = web.CreateBrowser();

        var response = await browser.GetAsync("/no-such-page", TestContext.Current.CancellationToken);
        var html = await response.ReadHtmlAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("There's no page at this address.", html);
        Assert.NotEqual(true, response.Headers.CacheControl?.NoStore);
    }

    // The state the server hands to WebAssembly: a base64 JSON object whose values are base64 JSON, one per key.
    private static Dictionary<string, string> WebAssemblyState(string html)
    {
        var match = WebAssemblyStateComment().Match(html);
        Assert.True(match.Success, "The page carries no WebAssembly component state.");
        using var outer = JsonDocument.Parse(Convert.FromBase64String(match.Groups[1].Value));
        return outer.RootElement.EnumerateObject().ToDictionary(
            entry => entry.Name,
            entry => Encoding.UTF8.GetString(Convert.FromBase64String(entry.Value.GetString()!)));
    }

    [GeneratedRegex("<!--Blazor-WebAssembly-Component-State:([A-Za-z0-9+/=]+)-->")]
    private static partial Regex WebAssemblyStateComment();
}