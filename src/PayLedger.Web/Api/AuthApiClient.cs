using System.Net.Http.Json;

using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Api;

// No resilience handler: a retry would only spend more of the API's login rate limit, which every dashboard user shares.
public sealed class AuthApiClient(HttpClient http)
{
    public async Task<ApiResult<TokenResponse>> CreateTokenAsync(string userName, string password, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/token")
        {
            Content = JsonContent.Create(new { userName, password }),
        };
        return await ApiTransport.SendAsync<TokenResponse>(http, request, cancellationToken);
    }
}