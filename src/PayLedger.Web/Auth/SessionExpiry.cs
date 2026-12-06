using Microsoft.AspNetCore.Components;

using PayLedger.Web.Client.Auth;

namespace PayLedger.Web.Auth;

public sealed class SessionExpiry(ApiSession session, NavigationManager navigation) : ISessionExpiry
{
    // Ends the server-side session, so the full page load that follows lands on the login page with a message.
    public async Task RedirectToLoginAsync()
    {
        await session.EndAsync();
        navigation.NavigateTo(LoginPage.Url(navigation, expired: true), forceLoad: true);
    }
}