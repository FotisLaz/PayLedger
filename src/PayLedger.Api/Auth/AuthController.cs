using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using PayLedger.Api.RateLimiting;

using PayLedger.Core.Users;
using PayLedger.Infrastructure.Users;

namespace PayLedger.Api.Auth;

[ApiController]
[Route("api/v1/auth")]
[AllowAnonymous]
public sealed class AuthController(UserQueries users, TokenIssuer tokenIssuer) : ControllerBase
{
    // Verified when the user doesn't exist, so an unknown name takes as long as a wrong password.
    private static readonly Lazy<string> DummyHash = new(() => PasswordHasher.Hash(Guid.NewGuid().ToString()));

    [HttpPost("token")]
    [EnableRateLimiting(RateLimitPolicies.Token)]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> CreateToken(TokenRequest request, CancellationToken cancellationToken)
    {
        var user = await users.FindCredentialsAsync(request.UserName, cancellationToken);
        var passwordMatches = PasswordHasher.Verify(request.Password, user?.PasswordHash ?? DummyHash.Value);

        if (user is null || !passwordMatches)
        {
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid user name or password.");
        }

        var token = tokenIssuer.Issue(user);
        return Ok(new TokenResponse(token.AccessToken, token.ExpiresAt));
    }
}