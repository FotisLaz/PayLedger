using System.Net;

using PayLedger.Web.Client.Api;
using PayLedger.Web.Client.History;
using PayLedger.Web.Tests.Support;

namespace PayLedger.Web.Tests.History;

public class BffHistoryClientTests
{
    private static readonly Guid AccountId = Guid.NewGuid();

    private readonly StubApi _bff = new();

    private BffHistoryClient Client => new(new HttpClient(_bff) { BaseAddress = new Uri("https://localhost/") });

    [Fact]
    public async Task Calls_go_to_the_bff_without_an_authorization_header()
    {
        _bff.Respond = _ => Task.FromResult(StubApi.Json(HttpStatusCode.OK, new HistoryPage([], null)));

        await Client.GetHistoryAsync(AccountId, "a b/c", 20, TestContext.Current.CancellationToken);
        await Client.GetAccountAsync(AccountId, TestContext.Current.CancellationToken);

        Assert.Equal(
            [$"/bff/accounts/{AccountId}/history?limit=20&cursor=a%20b%2Fc", $"/bff/accounts/{AccountId}"],
            _bff.Sent.Select(r => r.PathAndQuery));
        Assert.All(_bff.Sent, request => Assert.Null(request.Authorization));
    }

    [Fact]
    public async Task History_page_is_read()
    {
        var entry = new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), "Transfer", -2_500, "EUR", DateTimeOffset.UtcNow);
        _bff.Respond = _ => Task.FromResult(StubApi.Json(HttpStatusCode.OK, new HistoryPage([entry], "page-2")));

        var result = await Client.GetHistoryAsync(AccountId, null, 20, TestContext.Current.CancellationToken);

        Assert.Null(result.Problem);
        Assert.Equal(entry, Assert.Single(result.Value!.Items));
        Assert.Equal("page-2", result.Value.NextCursor);
    }

    [Fact]
    public async Task Unauthorized_answer_is_flagged()
    {
        _bff.Respond = _ => Task.FromResult(StubApi.Problem(HttpStatusCode.Unauthorized, "Unauthorized"));

        var result = await Client.GetHistoryAsync(AccountId, null, 20, TestContext.Current.CancellationToken);

        Assert.True(result.IsUnauthorized);
    }

    [Fact]
    public async Task Problem_keeps_the_title_and_trace_id()
    {
        _bff.Respond = _ => Task.FromResult(StubApi.Problem(HttpStatusCode.NotFound, "Not Found", traceId: "0af7651916cd43dd8448eb211c80319c"));

        var result = await Client.GetAccountAsync(AccountId, TestContext.Current.CancellationToken);

        Assert.Null(result.Value);
        Assert.Equal(404, result.StatusCode);
        Assert.Equal("Not Found", result.Problem!.Title);
        Assert.Equal("0af7651916cd43dd8448eb211c80319c", result.Problem.TraceId);
    }

    [Fact]
    public async Task No_answer_says_the_dashboard_server_is_not_answering()
    {
        _bff.Respond = _ => throw new HttpRequestException("connection refused");

        var result = await Client.GetAccountAsync(AccountId, TestContext.Current.CancellationToken);

        Assert.Null(result.StatusCode);
        Assert.Equal("The dashboard server isn't answering.", result.Problem!.Title);
    }

    // Program.cs gives the real client 20 seconds. The short timeout here only keeps the test fast.
    [Fact]
    public async Task Hanging_dashboard_server_times_out_as_not_answering()
    {
        var client = new BffHistoryClient(new HttpClient(new NeverAnswers())
        {
            BaseAddress = new Uri("https://localhost/"),
            Timeout = TimeSpan.FromMilliseconds(100),
        });

        var result = await client.GetHistoryAsync(AccountId, null, 20, TestContext.Current.CancellationToken);

        Assert.Null(result.Value);
        Assert.Null(result.StatusCode);
        Assert.Equal(ApiProblem.DashboardUnavailable().Title, result.Problem!.Title);
    }

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable: the delay only ends by cancellation.");
        }
    }
}