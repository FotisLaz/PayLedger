using Microsoft.AspNetCore.Components;

using PayLedger.Web.Client.Api;
using PayLedger.Web.Client.Auth;

namespace PayLedger.Web.Client.Components.Shared;

public abstract class ApiPageBase : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource _closed = new();

    // Cancels the page's reads when the user leaves it or the circuit goes away.
    protected CancellationToken PageClosed => _closed.Token;

    protected bool IsClosed => _closed.IsCancellationRequested;

    [Inject]
    private ISessionExpiry Expiry { get; set; } = default!;

    // True when the API said the token is no longer valid. The page is then on its way to the login page.
    protected async Task<bool> SessionEndedAsync<T>(ApiResult<T> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.IsUnauthorized)
        {
            return false;
        }

        await Expiry.RedirectToLoginAsync();
        return true;
    }

    public void Dispose()
    {
        _closed.Cancel();
        GC.SuppressFinalize(this);
    }
}