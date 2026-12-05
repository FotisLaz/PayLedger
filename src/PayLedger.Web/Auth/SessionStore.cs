using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Memory;

namespace PayLedger.Web.Auth;

// Keeps each sign-in, including the API token, in server memory. The auth cookie only carries the session id,
// encrypted, so the token never leaves the server.
public sealed class SessionStore(IMemoryCache cache, TimeProvider timeProvider) : ITicketStore
{
    public const string AccessTokenName = "access_token";

    public Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var sessionId = ticket.Principal.FindFirst(SessionClaims.SessionId)?.Value
            ?? throw new InvalidOperationException("A sign-in needs a session id claim.");

        Put(sessionId, ticket);
        return Task.FromResult(sessionId);
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        Put(key, ticket);
        return Task.CompletedTask;
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key) => Task.FromResult(Find(key));

    public Task RemoveAsync(string key)
    {
        cache.Remove(CacheKey(key));
        return Task.CompletedTask;
    }

    public string? FindAccessToken(string sessionId) => Find(sessionId)?.Properties.GetTokenValue(AccessTokenName);

    // The cache evicts by the system clock. Whether a session is still valid is decided here, with TimeProvider.
    private AuthenticationTicket? Find(string sessionId) =>
        cache.TryGetValue(CacheKey(sessionId), out AuthenticationTicket? ticket)
            && ticket!.Properties.ExpiresUtc is { } expiresAt
            && expiresAt > timeProvider.GetUtcNow()
            ? ticket
            : null;

    private void Put(string sessionId, AuthenticationTicket ticket)
    {
        var lifetime = (ticket.Properties.ExpiresUtc ?? timeProvider.GetUtcNow()) - timeProvider.GetUtcNow();
        if (lifetime <= TimeSpan.Zero)
        {
            cache.Remove(CacheKey(sessionId));
            return;
        }

        cache.Set(CacheKey(sessionId), ticket, lifetime);
    }

    private static string CacheKey(string sessionId) => $"{CookieAuthenticationDefaults.AuthenticationScheme}:session:{sessionId}";
}