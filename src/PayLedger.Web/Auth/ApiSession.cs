using Microsoft.AspNetCore.Components.Authorization;

namespace PayLedger.Web.Auth;

// The signed-in user's session as the current scope sees it: the request during prerender, the circuit afterwards.
// The circuit's user is captured when the circuit starts, and each call looks the token up by its session id, so
// signing out or expiry takes effect in open circuits too.
public sealed class ApiSession(AuthenticationStateProvider authenticationState, SessionStore sessions)
{
    public async Task<string?> GetSessionIdAsync()
    {
        var state = await authenticationState.GetAuthenticationStateAsync();
        return state.User.FindFirst(SessionClaims.SessionId)?.Value;
    }

    public async Task<string?> GetAccessTokenAsync() =>
        await GetSessionIdAsync() is { } sessionId ? sessions.FindAccessToken(sessionId) : null;

    public async Task EndAsync()
    {
        if (await GetSessionIdAsync() is { } sessionId)
        {
            await sessions.RemoveAsync(sessionId);
        }
    }
}