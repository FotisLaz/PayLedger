namespace PayLedger.Api.Auth;

// Short JWT claim names, used as-is because inbound claim mapping is turned off.
public static class PayLedgerClaims
{
    public const string Subject = "sub";
    public const string Role = "role";
}