using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Microsoft.AspNetCore.WebUtilities;

using PayLedger.Web.Auth;
using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Api;

// Resolved in the caller's scope (the circuit, or the request during prerender), so it sees that scope's session.
// The token is set per request here rather than in a DelegatingHandler, because IHttpClientFactory builds handlers
// in a scope of its own, where the circuit's user isn't known.
public sealed class PayLedgerApiClient(HttpClient http, ApiSession session)
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const int AccountPageSize = 100;

    public Task<ApiResult<AccountPage>> ListAccountsAsync(string? cursor, CancellationToken cancellationToken) =>
        SendAsync<AccountPage>(Get(WithQuery("api/v1/accounts", AccountPageSize, cursor)), cancellationToken);

    public Task<ApiResult<Account>> GetAccountAsync(Guid accountId, CancellationToken cancellationToken) =>
        SendAsync<Account>(Get($"api/v1/accounts/{accountId}"), cancellationToken);

    public Task<ApiResult<HistoryPage>> GetHistoryAsync(Guid accountId, string? cursor, int limit, CancellationToken cancellationToken) =>
        SendAsync<HistoryPage>(Get(WithQuery($"api/v1/accounts/{accountId}/history", limit, cursor)), cancellationToken);

    public Task<ApiResult<ReconciliationReport>> GetReconciliationAsync(CancellationToken cancellationToken) =>
        SendAsync<ReconciliationReport>(Get("api/v1/reconciliation"), cancellationToken);

    // Every retry of the resilience handler resends this same message, so the same Idempotency-Key.
    public Task<ApiResult<Transfer>> CreateTransferAsync(TransferRequest transfer, string idempotencyKey, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/transfers") { Content = JsonContent.Create(transfer) };
        request.Headers.Add(IdempotencyKeyHeader, idempotencyKey);
        return SendAsync<Transfer>(request, cancellationToken);
    }

    private async Task<ApiResult<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        {
            if (await session.GetAccessTokenAsync() is not { } token)
            {
                return ApiResult<T>.SessionEnded();
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await ApiTransport.SendAsync<T>(http, request, cancellationToken);
        }
    }

    private static HttpRequestMessage Get(string uri) => new(HttpMethod.Get, uri);

    private static string WithQuery(string path, int limit, string? cursor)
    {
        var query = new Dictionary<string, string?> { ["limit"] = limit.ToString(CultureInfo.InvariantCulture) };
        if (cursor is not null)
        {
            query["cursor"] = cursor;
        }

        return QueryHelpers.AddQueryString(path, query);
    }
}