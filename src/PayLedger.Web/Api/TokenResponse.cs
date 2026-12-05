namespace PayLedger.Web.Api;

public sealed record TokenResponse(string AccessToken, DateTimeOffset ExpiresAt);