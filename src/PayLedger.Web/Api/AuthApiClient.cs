using System.Net;
using System.Net.Http.Json;

using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Api;

// No resilience handler: a retry would only spend more of the API's login rate limit.
public sealed class AuthApiClient(HttpClient http)
{
    private const string ForwardedForHeader = "X-Forwarded-For";

    // The API counts logins per address. It believes this header only from a proxy it trusts, and otherwise counts the
    // Web app's own address, so then all dashboard users share one limit (ADR 0019).
    public async Task<ApiResult<TokenResponse>> CreateTokenAsync(
        string userName, string password, IPAddress? browserAddress, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/token")
        {
            Content = JsonContent.Create(new { userName, password }),
        };
        if (browserAddress is not null)
        {
            request.Headers.Add(ForwardedForHeader, browserAddress.ToString());
        }

        return await ApiTransport.SendAsync<TokenResponse>(http, request, cancellationToken);
    }
}