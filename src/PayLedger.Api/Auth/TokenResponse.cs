namespace PayLedger.Api.Auth;

public sealed record TokenResponse(string AccessToken, DateTimeOffset ExpiresAt);