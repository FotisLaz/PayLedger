namespace PayLedger.Web.Client.Auth;

// What a page does when its calls are answered 401: end the session where this side can, then reload into the
// login page, which says the session expired. The Server and WebAssembly sides each have their own.
public interface ISessionExpiry
{
    Task RedirectToLoginAsync();
}