using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace PayLedger.Api.Auth;

internal sealed class ConfigureJwtBearerOptions(IOptions<JwtOptions> jwtOptions, TimeProvider timeProvider)
    : IConfigureNamedOptions<JwtBearerOptions>
{
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
        {
            return;
        }

        var jwt = jwtOptions.Value;
        options.MapInboundClaims = false;
        options.TimeProvider = timeProvider;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = TokenIssuer.CreateSigningKey(jwt.SigningKey),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = PayLedgerClaims.Subject,
            RoleClaimType = PayLedgerClaims.Role,
            ClockSkew = ClockSkew,
            LifetimeValidator = IsWithinLifetime,
        };
    }

    // The built-in lifetime check reads the system clock, so expiry is checked against the injected TimeProvider instead.
    private bool IsWithinLifetime(DateTime? notBefore, DateTime? expires, SecurityToken token, TokenValidationParameters parameters)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        return expires is { } expiresAt
            && expiresAt.Add(ClockSkew) >= now
            && (notBefore is not { } notBeforeAt || notBeforeAt.Subtract(ClockSkew) <= now);
    }

    public void Configure(JwtBearerOptions options) => Configure(Options.DefaultName, options);
}