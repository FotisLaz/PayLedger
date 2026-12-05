using PayLedger.Web.Tests.Support;

using WireMock.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PayLedger.Web.Tests.Host;

public static class ApiStubs
{
    public const string TokenPath = "/api/v1/auth/token";
    public const string AccountsPath = "/api/v1/accounts";
    public const string TransfersPath = "/api/v1/transfers";
    public const string ReconciliationPath = "/api/v1/reconciliation";

    public static readonly Guid AliceEur = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301");

    public static string StubToken(this WireMockServer api, string role, DateTimeOffset expiresAt)
    {
        var token = FakeJwt.Create(role);
        api.Given(Request.Create().WithPath(TokenPath).UsingPost())
            .RespondWith(Json(200, new { accessToken = token, expiresAt }));
        return token;
    }

    public static void StubAccounts(this WireMockServer api) =>
        api.Given(Request.Create().WithPath(AccountsPath).UsingGet())
            .RespondWith(Json(200, new
            {
                items = new[]
                {
                    new
                    {
                        id = AliceEur,
                        ownerId = Guid.NewGuid(),
                        name = "Alice EUR",
                        currency = "EUR",
                        balance = 100_000,
                        overdraftLimit = 0,
                        createdAt = DateTimeOffset.UtcNow,
                    },
                },
                nextCursor = (string?)null,
            }));

    public static void Answer(this WireMockServer api, string path, IResponseBuilder response) =>
        api.Given(Request.Create().WithPath(path)).RespondWith(response);

    public static IResponseBuilder Json(int status, object body) =>
        Response.Create().WithStatusCode(status).WithHeader("Content-Type", "application/json").WithBodyAsJson(body);

    public static IReadOnlyList<ILogEntry> CallsTo(this WireMockServer api, string path) =>
        [.. api.LogEntries.Where(e => e.RequestMessage?.Path == path)];
}