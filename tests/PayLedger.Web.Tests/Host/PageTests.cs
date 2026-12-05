using System.Net;

namespace PayLedger.Web.Tests.Host;

// Prerendered pages: what a browser receives before the circuit starts.
public class PageTests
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
}