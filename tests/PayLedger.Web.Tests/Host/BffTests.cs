using System.Net;
using System.Security.Claims;
using System.Text.Json;

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace PayLedger.Web.Tests.Host;

// The endpoints the account page calls while it runs in WebAssembly.
public class BffTests
{
    private static readonly string AccountPath = $"/bff/accounts/{ApiStubs.AliceEur}";
    private static readonly string HistoryPath = $"/bff/accounts/{ApiStubs.AliceEur}/history?limit=20";

    [Fact]
    public async Task Anonymous_call_returns_401_problem_not_a_redirect()
    {
        await using var web = new WebFactory();
        var browser = web.CreateBrowser();

        var response = await browser.GetAsync(HistoryPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        await AssertProblemAsync(response);
        Assert.Empty(web.Api.CallsTo(ApiStubs.HistoryPath(ApiStubs.AliceEur)));
    }

    [Fact]
    public async Task Call_after_the_session_expired_returns_401()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubHistory(ApiStubs.AliceEur);
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        web.Clock.Advance(TimeSpan.FromHours(1));
        var response = await browser.GetAsync(HistoryPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        await AssertProblemAsync(response);
        Assert.Empty(web.Api.CallsTo(ApiStubs.HistoryPath(ApiStubs.AliceEur)));
    }

    [Fact]
    public async Task Api_401_ends_the_session_and_returns_401()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.Answer(ApiStubs.HistoryPath(ApiStubs.AliceEur), ApiStubs.Json(401, new { status = 401, title = "Unauthorized" }));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var response = await browser.GetAsync(HistoryPath, TestContext.Current.CancellationToken);
        var again = await browser.GetAsync(HistoryPath, TestContext.Current.CancellationToken);
        var page = await browser.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await AssertProblemAsync(response);
        Assert.Equal("Your session has expired.", problem.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Single(web.Api.CallsTo(ApiStubs.HistoryPath(ApiStubs.AliceEur)));
        Assert.Equal(HttpStatusCode.Found, page.StatusCode);
        Assert.StartsWith("/login?", Browser.PathOf(page.Headers.Location));
    }

    [Fact]
    public async Task Another_users_account_returns_404_as_the_api_says()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.Answer(
            ApiStubs.AccountPath(ApiStubs.AliceEur),
            ApiStubs.Json(404, new { status = 404, title = "Not Found", traceId = "0af7651916cd43dd8448eb211c80319c" }));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var response = await browser.GetAsync(AccountPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await AssertProblemAsync(response);
        Assert.Equal("Not Found", problem.GetProperty("title").GetString());
        Assert.Equal("0af7651916cd43dd8448eb211c80319c", problem.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task History_returns_the_page_and_calls_the_api_with_the_token()
    {
        await using var web = new WebFactory();
        var token = web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubHistory(ApiStubs.AliceEur);
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var response = await browser.GetAsync($"{HistoryPath}&cursor=page-2", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(-2_500, body.RootElement.GetProperty("items")[0].GetProperty("amount").GetInt64());
        Assert.Equal("page-2", body.RootElement.GetProperty("nextCursor").GetString());

        var call = Assert.Single(web.Api.CallsTo(ApiStubs.HistoryPath(ApiStubs.AliceEur)));
        Assert.Equal($"Bearer {token}", call.RequestMessage!.Headers!["Authorization"].Single());
        Assert.Equal("20", call.RequestMessage.Query!["limit"].Single());
        Assert.Equal("page-2", call.RequestMessage.Query["cursor"].Single());
    }

    [Fact]
    public async Task Api_down_returns_502_problem_with_a_trace_id()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();
        web.Api.Stop();

        var response = await browser.GetAsync(HistoryPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var problem = await AssertProblemAsync(response);
        Assert.Equal("The PayLedger API isn't answering.", problem.GetProperty("title").GetString());
        Assert.DoesNotContain("Exception", problem.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bad_query_returns_400_problem_not_an_html_page()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var response = await browser.GetAsync($"/bff/accounts/{ApiStubs.AliceEur}/history?limit=many", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertProblemAsync(response);
    }

    // No endpoint matches, so this is the pages' re-executing status page's case too. /bff must not get the HTML one.
    [Fact]
    public async Task Unknown_bff_path_returns_404_problem_not_an_html_page()
    {
        await using var web = new WebFactory();
        var browser = web.CreateBrowser();

        var response = await browser.GetAsync("/bff/no-such-endpoint", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertProblemAsync(response);
    }

    [Fact]
    public async Task Token_never_appears_in_any_bff_response()
    {
        await using var web = new WebFactory();
        var token = web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubAccount(ApiStubs.AliceEur);
        web.Api.StubHistory(ApiStubs.AliceEur);
        var other = Guid.NewGuid();
        web.Api.Answer(ApiStubs.AccountPath(other), ApiStubs.Json(404, new { status = 404, title = "Not Found" }));
        var rejected = Guid.NewGuid();
        web.Api.Answer(ApiStubs.AccountPath(rejected), ApiStubs.Json(401, new { status = 401, title = "Unauthorized" }));
        var browser = web.CreateBrowser();
        var anonymous = await web.CreateBrowser().GetAsync(HistoryPath, TestContext.Current.CancellationToken);
        await browser.LogInAsync();

        List<HttpResponseMessage> responses =
        [
            anonymous,
            await browser.GetAsync(AccountPath, TestContext.Current.CancellationToken),
            await browser.GetAsync(HistoryPath, TestContext.Current.CancellationToken),
            await browser.GetAsync($"/bff/accounts/{other}", TestContext.Current.CancellationToken),
        ];
        responses.Add(await browser.GetAsync($"/bff/accounts/{rejected}", TestContext.Current.CancellationToken));
        await browser.LogInAsync();
        web.Api.Stop();
        responses.Add(await browser.GetAsync(AccountPath, TestContext.Current.CancellationToken));

        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.Unauthorized, HttpStatusCode.BadGateway],
            responses.Select(r => r.StatusCode));
        foreach (var response in responses)
        {
            var headers = string.Join('\n', response.Headers.Concat(response.Content.Headers).SelectMany(h => h.Value));
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain(token, headers, StringComparison.Ordinal);
            Assert.DoesNotContain(token, body, StringComparison.Ordinal);
            Assert.DoesNotContain("Bearer", body, StringComparison.Ordinal);
            Assert.True(response.Headers.CacheControl?.NoStore, $"{(int)response.StatusCode} is missing Cache-Control: no-store.");
        }
    }

    // The cursor comes from the browser now, so it must reach the API as one query value and nothing more.
    [Fact]
    public async Task Cursor_from_the_browser_reaches_the_api_as_one_encoded_value()
    {
        const string cursor = "a&limit=999&accountId=x?y=1#frag/../../transfers";
        await using var web = new WebFactory();
        var token = web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubHistory(ApiStubs.AliceEur);
        var browser = web.CreateBrowser();
        await browser.LogInAsync();

        var response = await browser.GetAsync($"{HistoryPath}&cursor={Uri.EscapeDataString(cursor)}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(web.Api.LogEntries, e => e.RequestMessage?.Path != ApiStubs.TokenPath).RequestMessage!;
        Assert.Equal("GET", call.Method);
        Assert.Equal(ApiStubs.HistoryPath(ApiStubs.AliceEur), call.Path);
        Assert.Equal(["cursor", "limit"], call.Query!.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(cursor, Assert.Single(call.Query["cursor"]));
        Assert.Equal("20", Assert.Single(call.Query["limit"]));
        Assert.Equal($"Bearer {token}", call.Headers!["Authorization"].Single());
    }

    // Skipping the cookie's user would leave ApiSession anonymous: the API would answer 401 and the BFF would sign
    // the user out. A host without the right provider must fail instead.
    [Fact]
    public async Task Bff_fails_without_signing_out_when_the_cookie_user_cannot_be_passed_on()
    {
        await using var web = new WebFactory();
        web.Api.StubToken("Customer", DateTimeOffset.UtcNow.AddHours(1));
        web.Api.StubHistory(ApiStubs.AliceEur);
        await using var misconfigured = web.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddScoped<AuthenticationStateProvider, AnonymousStateProvider>()));
        var browser = misconfigured.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        await browser.LogInAsync();

        var response = await browser.GetAsync(HistoryPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"), "The BFF signed the session out.");
        Assert.Empty(web.Api.CallsTo(ApiStubs.HistoryPath(ApiStubs.AliceEur)));
    }

    // Every BFF error is a ProblemDetails with the trace id, and nothing from the BFF is cached.
    private static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Matches("^[0-9a-f]{32}$", body.RootElement.GetProperty("traceId").GetString());
        Assert.Equal((int)response.StatusCode, body.RootElement.GetProperty("status").GetInt32());
        return body.RootElement.Clone();
    }

    private sealed class AnonymousStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal()));
    }
}