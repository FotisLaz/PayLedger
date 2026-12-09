using System.Text.Json;

using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PayLedger.IntegrationTests.Support;

public sealed record TestCharge(
    string Id, string Reference, long Amount, string Currency, string Status, string? FailureReason = null, DateTimeOffset? CreatedAt = null);

// WireMock stubs for GET /charges, the provider's lookups. A stub for one reference wins over the catch-all answer.
public static class TestLookups
{
    private const string ChargesPath = "/charges";
    private const int CatchAllPriority = 100;

    public static TestCharge Charge(Guid depositId, string status, long amount, string currency = "EUR", string? failureReason = null) =>
        new($"ch_{depositId}", depositId.ToString(), amount, currency, status, failureReason);

    // Every lookup answers an empty list: the provider knows no charge.
    public static void KnowNoCharges(WireMockServer server, TimeSpan? delay = null)
    {
        var response = List([], hasMore: false);
        server.Given(Lookups()).AtPriority(CatchAllPriority).RespondWith(delay is { } d ? response.WithDelay(d) : response);
    }

    public static void AnswerLookups(WireMockServer server, int statusCode, TimeSpan? delay = null)
    {
        var response = Response.Create().WithStatusCode(statusCode);
        server.Given(Lookups()).AtPriority(CatchAllPriority).RespondWith(delay is { } d ? response.WithDelay(d) : response);
    }

    public static void Know(WireMockServer server, TestCharge charge, TimeSpan? delay = null)
    {
        var response = List([charge], hasMore: false);
        server.Given(Lookups().WithParam("reference", charge.Reference)).AtPriority(1)
            .RespondWith(delay is { } d ? response.WithDelay(d) : response);
    }

    public static void AnswerLookupWith(WireMockServer server, string reference, string body) =>
        server.Given(Lookups().WithParam("reference", reference)).AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(body));

    // The window listing, in pages chained by startingAfter. Lookups by reference still go to their own stubs.
    public static void ListCharges(WireMockServer server, IReadOnlyList<TestCharge> charges, int pageSize = 100)
    {
        var pages = charges.Chunk(pageSize).ToList();
        if (pages.Count == 0)
        {
            pages.Add([]);
        }

        for (var i = 0; i < pages.Count; i++)
        {
            var request = Lookups().WithParam("createdFrom", MatchBehaviour.AcceptOnMatch);
            if (i > 0)
            {
                request = request.WithParam("startingAfter", pages[i - 1][^1].Id);
            }

            server.Given(request).AtPriority(i == 0 ? 50 : 10).RespondWith(List(pages[i], hasMore: i < pages.Count - 1));
        }
    }

    // A first page that says there is more but holds no charges, so there is no charge id to continue after.
    public static void ListEmptyPageWithMore(WireMockServer server) =>
        server.Given(Lookups().WithParam("createdFrom", MatchBehaviour.AcceptOnMatch)).AtPriority(50).RespondWith(List([], hasMore: true));

    public static void AnswerListings(WireMockServer server, int statusCode) =>
        server.Given(Lookups().WithParam("createdFrom", MatchBehaviour.AcceptOnMatch)).AtPriority(50)
            .RespondWith(Response.Create().WithStatusCode(statusCode));

    public static IReadOnlyList<string> LookedUpReferences(this WireMockServer server) =>
        [.. server.LogEntries
            .Select(e => e.RequestMessage)
            .Where(m => m?.Path == ChargesPath && m.Method == "GET" && m.Query?.ContainsKey("reference") == true)
            .Select(m => m!.Query!["reference"].Single())];

    public static IResponseBuilder List(IEnumerable<TestCharge> charges, bool hasMore) =>
        Response.Create()
            .WithStatusCode(200)
            .WithHeader("Content-Type", "application/json")
            .WithBody(JsonSerializer.Serialize(
                new
                {
                    data = charges.Select(c => new
                    {
                        id = c.Id,
                        reference = c.Reference,
                        amount = c.Amount,
                        currency = c.Currency,
                        status = c.Status,
                        failureReason = c.FailureReason,
                        createdAt = c.CreatedAt ?? DateTimeOffset.UtcNow,
                    }),
                    hasMore,
                },
                JsonSerializerOptions.Web));

    private static IRequestBuilder Lookups() => Request.Create().WithPath(ChargesPath).UsingGet();
}