namespace PayLedger.Web.Client.Auth;

public static class ReturnUrl
{
    // Only a path on this site. "//host" and "/\host" are treated by browsers as another host.
    public static string Sanitize(string? url) =>
        url is ['/', ..] && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
            && !url.Any(char.IsControl)
            ? url
            : "/";
}