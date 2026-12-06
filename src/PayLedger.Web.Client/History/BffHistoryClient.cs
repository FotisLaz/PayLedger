using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Client.History;

// The account page in WebAssembly. It calls the Web app's own /bff endpoints; the browser adds the session cookie by
// itself, and there is no token on this side to add.
public sealed class BffHistoryClient(HttpClient http) : IHistoryClient
{
    public Task<ApiResult<Account>> GetAccountAsync(Guid accountId, CancellationToken cancellationToken) =>
        GetAsync($"bff/accounts/{accountId}", BffJsonContext.Default.Account, cancellationToken);

    public Task<ApiResult<HistoryPage>> GetHistoryAsync(Guid accountId, string? cursor, int limit, CancellationToken cancellationToken)
    {
        var query = "limit=" + limit.ToString(CultureInfo.InvariantCulture);
        if (cursor is not null)
        {
            query += "&cursor=" + Uri.EscapeDataString(cursor);
        }

        return GetAsync($"bff/accounts/{accountId}/history?{query}", BffJsonContext.Default.HistoryPage, cancellationToken);
    }

    // Like ApiTransport on the server: every failure becomes an ApiResult, so the page never sees an exception.
    private async Task<ApiResult<T>> GetAsync<T>(string uri, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(uri, cancellationToken);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                var value = await response.Content.ReadFromJsonAsync(type, cancellationToken);
                return value is null ? ApiResult<T>.Unreadable() : new ApiResult<T>(value, null, status, false, null);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new ApiResult<T>(default, ApiProblem.Parse(status, body), status, false, null);
        }
        catch (JsonException)
        {
            return ApiResult<T>.Unreadable();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return new ApiResult<T>(default, ApiProblem.DashboardUnavailable(), null, false, null);
        }
    }
}