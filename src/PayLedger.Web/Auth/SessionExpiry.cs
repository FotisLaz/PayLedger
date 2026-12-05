using Microsoft.AspNetCore.Components;

namespace PayLedger.Web.Auth;

public sealed class SessionExpiry(ApiSession session, NavigationManager navigation)
{
    public const string LoginPath = "/login";

    // Ends the server-side session, so the full page load that follows lands on the login page with a message.
    public async Task RedirectToLoginAsync()
    {
        await session.EndAsync();
        var returnUrl = "/" + navigation.ToBaseRelativePath(navigation.Uri);
        navigation.NavigateTo($"{LoginPath}?expired=true&returnUrl={Uri.EscapeDataString(returnUrl)}", forceLoad: true);
    }
}