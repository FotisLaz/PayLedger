using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

using PayLedger.Infrastructure.Provider;

using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PayLedger.IntegrationTests.Support;

public sealed record ChargeRequestLog(string? IdempotencyKey, string? Body);

// WireMock stubs for POST /charges. An accepted charge's id is "ch_" plus the Idempotency-Key, so the same key
// always gets the same charge, like the real provider.
public static class TestProvider
{
    private const string ChargesPath = "/charges";
    private const string FailingScenario = "fails first";

    public static WireMockServer Start() => WireMockServer.Start();

    public static void AcceptCharges(WireMockServer server, TimeSpan? delay = null)
    {
        server.ResetMappings();
        server.Given(Charges()).RespondWith(Accepted(delay));
    }

    public static void AnswerCharges(WireMockServer server, int statusCode)
    {
        server.ResetMappings();
        server.Given(Charges()).RespondWith(Response.Create().WithStatusCode(statusCode));
    }

    public static void FailFirstChargeThenAccept(WireMockServer server, int statusCode)
    {
        server.ResetMappings();
        server.Given(Charges()).InScenario(FailingScenario).WillSetStateTo("failed once")
            .RespondWith(Response.Create().WithStatusCode(statusCode));
        server.Given(Charges()).InScenario(FailingScenario).WhenStateIs("failed once")
            .RespondWith(Accepted(delay: null));
    }

    public static IReadOnlyList<ChargeRequestLog> ChargeRequests(this WireMockServer server) =>
        [.. server.LogEntries
            .Select(e => e.RequestMessage)
            .Where(m => m?.Path == ChargesPath && m.Method == "POST")
            .Select(m => new ChargeRequestLog(
                m!.Headers?
                    .FirstOrDefault(h => string.Equals(h.Key, ProviderClient.IdempotencyKeyHeader, StringComparison.OrdinalIgnoreCase))
                    .Value?.FirstOrDefault(),
                m.Body))];

    // WireMock logs a request only after its response is finished, so a delayed stub shows up late. This waits for
    // the expected number and then returns whatever is logged, so a test can still see one too many.
    public static async Task<IReadOnlyList<ChargeRequestLog>> WaitForChargeRequestsAsync(this WireMockServer server, int count)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (server.ChargeRequests().Count < count && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return server.ChargeRequests();
    }

    public static IReadOnlyList<ChargeRequestLog> ChargeRequestsFor(this WireMockServer server, Guid depositId) =>
        [.. server.ChargeRequests().Where(r => r.IdempotencyKey == depositId.ToString())];

    // A host of its own, so its circuit breaker and provider stub can't affect other tests.
    public static WebApplicationFactory<Program> WithProvider(
        this WebApplicationFactory<Program> factory, WireMockServer server, params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Provider:BaseUrl", server.Url);
            foreach (var (key, value) in settings)
            {
                b.UseSetting(key, value);
            }
        });

    private static IRequestBuilder Charges() => Request.Create().WithPath(ChargesPath).UsingPost();

    private static IResponseBuilder Accepted(TimeSpan? delay)
    {
        var response = Response.Create()
            .WithStatusCode(202)
            .WithHeader("Content-Type", "application/json")
            .WithBody("""{"id":"ch_{{request.headers.Idempotency-Key}}","status":"pending"}""")
            .WithTransformer();
        return delay is { } d ? response.WithDelay(d) : response;
    }
}