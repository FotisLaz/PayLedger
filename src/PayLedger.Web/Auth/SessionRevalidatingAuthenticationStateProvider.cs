using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace PayLedger.Web.Auth;

// An open page notices within a minute that its session expired or was signed out, without waiting for a 401.
public sealed class SessionRevalidatingAuthenticationStateProvider(ILoggerFactory loggerFactory, SessionStore sessions)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken) =>
        Task.FromResult(
            authenticationState.User.FindFirst(SessionClaims.SessionId)?.Value is { } sessionId
            && sessions.FindAccessToken(sessionId) is not null);
}