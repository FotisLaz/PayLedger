using System.Net.Http.Headers;
using System.Net.Http.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Auth;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

public sealed record TestUser(Guid Id, string UserName, string Password, UserRole Role);

public static class TestUsers
{
    public const string Password = "integration-test-password";

    // PBKDF2 is slow on purpose, so every test user shares one hash.
    private static readonly Lazy<string> PasswordHash = new(() => PasswordHasher.Hash(Password));

    public static async Task<TestUser> CreateUserAsync(this WebApplicationFactory<Program> factory, UserRole role)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var user = User.Register($"{role}-{Guid.NewGuid():N}", role, PasswordHash.Value, time);
        db.Users.Add(user);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return new TestUser(user.Id, user.UserName, Password, role);
    }

    public static async Task<(HttpClient Client, TestUser User)> CreateAuthenticatedClientAsync(this WebApplicationFactory<Program> factory, UserRole role)
    {
        var user = await factory.CreateUserAsync(role);
        var client = factory.CreateClient();
        var token = await client.GetTokenAsync(user.UserName, user.Password);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, user);
    }

    public static async Task<string> GetTokenAsync(this HttpClient client, string userName, string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/token", new { userName, password }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(TestContext.Current.CancellationToken);
        return body!.AccessToken;
    }
}