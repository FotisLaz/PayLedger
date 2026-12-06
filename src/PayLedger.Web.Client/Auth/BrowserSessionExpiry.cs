using Microsoft.AspNetCore.Components;

namespace PayLedger.Web.Client.Auth;

// In WebAssembly the BFF has already ended the session when it answers 401, so all that's left is a full reload:
// the login page is static SSR on the server, not a page this side can render.
public sealed class BrowserSessionExpiry(NavigationManager navigation) : ISessionExpiry
{
    public Task RedirectToLoginAsync()
    {
        navigation.NavigateTo(LoginPage.Url(navigation, expired: true), forceLoad: true);
        return Task.CompletedTask;
    }
}