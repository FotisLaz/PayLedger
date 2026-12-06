using Microsoft.AspNetCore.Components;

namespace PayLedger.Web.Client.Auth;

public static class LoginPage
{
    public const string Path = "/login";

    // The return URL is always a path on this site. Leading slashes are collapsed, so "https://host//evil.example"
    // comes back as "/evil.example" and never as the protocol-relative "//evil.example".
    public static string Url(NavigationManager navigation, bool expired)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var returnUrl = "/" + navigation.ToBaseRelativePath(navigation.Uri).TrimStart('/', '\\');
        var expiredQuery = expired ? "expired=true&" : string.Empty;
        return $"{Path}?{expiredQuery}returnUrl={Uri.EscapeDataString(returnUrl)}";
    }
}