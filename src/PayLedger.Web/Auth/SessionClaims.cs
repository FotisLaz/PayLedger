namespace PayLedger.Web.Auth;

public static class SessionClaims
{
    // A random id per sign-in. It keys the server-side session that holds the API token.
    public const string SessionId = "sid";
    public const string Subject = "sub";
    public const string Name = "name";
    public const string Role = "role";
}