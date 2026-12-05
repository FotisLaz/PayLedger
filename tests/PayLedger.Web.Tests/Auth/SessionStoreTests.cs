using System.Security.Claims;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;

using PayLedger.Web.Auth;
using PayLedger.Web.Tests.Support;

namespace PayLedger.Web.Tests.Auth;

public class SessionStoreTests
{
    private readonly TestClock _clock = new();

    [Fact]
    public async Task Token_is_found_by_session_id_until_the_session_expires()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new SessionStore(cache, _clock);
        var key = await store.StoreAsync(Ticket("s1", "the-token", _clock.GetUtcNow().AddHours(1)));

        Assert.Equal("s1", key);
        Assert.Equal("the-token", store.FindAccessToken("s1"));

        _clock.Advance(TimeSpan.FromHours(1));

        Assert.Null(store.FindAccessToken("s1"));
        Assert.Null(await store.RetrieveAsync("s1"));
    }

    [Fact]
    public async Task Removed_session_has_no_token()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new SessionStore(cache, _clock);
        await store.StoreAsync(Ticket("s1", "the-token", _clock.GetUtcNow().AddHours(1)));

        await store.RemoveAsync("s1");

        Assert.Null(store.FindAccessToken("s1"));
    }

    [Fact]
    public async Task Ticket_without_a_session_id_is_refused()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new SessionStore(cache, _clock);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity("test")), "Cookies");

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(ticket));
    }

    public static AuthenticationTicket Ticket(string sessionId, string token, DateTimeOffset expiresAt)
    {
        var identity = new ClaimsIdentity([new Claim(SessionClaims.SessionId, sessionId)], "test");
        var properties = new AuthenticationProperties { ExpiresUtc = expiresAt };
        properties.StoreTokens([new AuthenticationToken { Name = SessionStore.AccessTokenName, Value = token }]);
        return new AuthenticationTicket(new ClaimsPrincipal(identity), properties, "Cookies");
    }
}