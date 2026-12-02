using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using PayLedger.Api.Auth;
using PayLedger.Core.Users;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AuthTests(ApiFactory factory)
{
    private const string AccountsUrl = "/api/v1/accounts";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Valid_credentials_return_a_token_that_the_api_accepts()
    {
        var user = await factory.CreateUserAsync(UserRole.Customer);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/token", new { user.UserName, user.Password }, _ct);
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(_ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        var accounts = await client.GetAsync(AccountsUrl, _ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(token.ExpiresAt > factory.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, accounts.StatusCode);
    }

    [Fact]
    public async Task Wrong_password_returns_401_problem()
    {
        var user = await factory.CreateUserAsync(UserRole.Customer);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/token", new { user.UserName, password = "wrong-password" }, _ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Unknown_user_returns_401_problem()
    {
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/token", new { userName = "nobody", password = TestUsers.Password }, _ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Request_without_a_token_returns_401_problem()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(AccountsUrl, _ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Request_with_a_tampered_token_returns_401()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;
        var token = client.DefaultRequestHeaders.Authorization!.Parameter!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token[..^4] + "AAAA");

        var response = await client.GetAsync(AccountsUrl, _ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Expired_token_is_rejected()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;

        try
        {
            factory.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(31));

            var response = await client.GetAsync(AccountsUrl, _ct);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    [Fact]
    public async Task Token_is_still_accepted_within_the_clock_skew()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;

        try
        {
            factory.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(20));

            var response = await client.GetAsync(AccountsUrl, _ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }
}