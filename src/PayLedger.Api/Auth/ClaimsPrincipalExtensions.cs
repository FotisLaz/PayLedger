using System.Security.Claims;

namespace PayLedger.Api.Auth;

public static class ClaimsPrincipalExtensions
{
    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(PayLedgerClaims.Subject), out var id)
            ? id
            : throw new InvalidOperationException("The principal has no valid subject claim.");
}