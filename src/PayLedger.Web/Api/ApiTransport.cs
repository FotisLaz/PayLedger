using System.Net.Http.Json;
using System.Text.Json;

using PayLedger.Web.Client.Api;

using Polly.CircuitBreaker;
using Polly.Timeout;

namespace PayLedger.Web.Api;

public static class ApiTransport
{
    public const string ReplayedHeader = "Idempotent-Replayed";

    // Turns every way a call can fail into an ApiResult, so a page never sees an exception from the API client.
    // A cancelled call also comes back as Unavailable: the page that cancelled it is gone and checks that first.
    public static async Task<ApiResult<T>> SendAsync<T>(HttpClient http, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            var status = (int)response.StatusCode;
            var replayed = response.Headers.TryGetValues(ReplayedHeader, out var values) && values.Contains("true");
            var retryAfter = response.Headers.RetryAfter?.Delta;

            if (response.IsSuccessStatusCode)
            {
                var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken);
                return new ApiResult<T>(value, null, status, replayed, retryAfter);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new ApiResult<T>(default, ApiProblem.Parse(status, body), status, replayed, retryAfter);
        }
        catch (JsonException)
        {
            return ApiResult<T>.Unreadable();
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or BrokenCircuitException or OperationCanceledException)
        {
            return ApiResult<T>.Unavailable();
        }
    }
}