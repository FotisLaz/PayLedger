using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

using PayLedger.Web.Api;

namespace PayLedger.Web.Auth;

public static class SessionSignIn
{
    // The token goes into the ticket's properties, which SessionStore keeps in memory. The cookie gets only the session id.
    public static async Task SignInAsync(HttpContext context, string userName, JwtPayload payload, TokenResponse token)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(token);

        var identity = new ClaimsIdentity(
            [
                new Claim(SessionClaims.SessionId, Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))),
                new Claim(SessionClaims.Subject, payload.Subject),
                new Claim(SessionClaims.Name, userName),
                new Claim(SessionClaims.Role, payload.Role),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme,
            SessionClaims.Name,
            SessionClaims.Role);

        // The session ends when the API token does. There is no refresh token, so it can't slide.
        var properties = new AuthenticationProperties { ExpiresUtc = token.ExpiresAt, IsPersistent = false, AllowRefresh = false };
        properties.StoreTokens([new AuthenticationToken { Name = SessionStore.AccessTokenName, Value = token.AccessToken }]);

        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
    }
}