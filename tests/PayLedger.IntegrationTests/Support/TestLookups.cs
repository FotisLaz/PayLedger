using System.Text.Json;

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