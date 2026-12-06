using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.WebUtilities;

using PayLedger.Web.Bff;
using PayLedger.Web.Client.Auth;

namespace PayLedger.Web.Auth;

public static class AuthServiceCollectionExtensions
{
    public const string CookieName = "payledger.session";
    public const string LogoutPath = "/auth/logout";

    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(1);

    public static IServiceCollection AddDashboardAuth(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddSingleton<SessionStore>();

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.ExpireTimeSpan = SessionLifetime;
                options.SlidingExpiration = false;
                options.LoginPath = LoginPage.Path;
                options.AccessDeniedPath = "/access-denied";
                options.ReturnUrlParameter = "returnUrl";
                options.Events.OnRedirectToLogin = RedirectToLogin;
            });
        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure<SessionStore, TimeProvider>((options, store, timeProvider) =>
            {
                options.SessionStore = store;
                options.TimeProvider = timeProvider;
            });

        services.AddAuthorization();
        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, SessionRevalidatingAuthenticationStateProvider>();
        services.AddScoped<ApiSession>();
        services.AddScoped<SessionExpiry>();
        services.AddScoped<ISessionExpiry>(sp => sp.GetRequiredService<SessionExpiry>());
        return services;
    }

    public static IEndpointRouteBuilder MapLogout(this IEndpointRouteBuilder endpoints)
    {
        // Signing out removes the server-side session too, so a copied cookie stops working at once.
        endpoints.MapPost(LogoutPath, async (HttpContext context) =>
            {
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.LocalRedirect(LoginPage.Path);
            })
            .WithMetadata(new RequireAntiforgeryTokenAttribute());
        return endpoints;
    }

    // A cookie that no longer finds its session means the session expired, so the login page can say so.
    // The BFF gets a 401 instead: its caller is fetch, which would follow the redirect to the login form.
    private static Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
    {
        if (BffEndpoints.IsBffRequest(context.HttpContext))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        var redirectUri = context.Request.Cookies.ContainsKey(CookieName)
            ? QueryHelpers.AddQueryString(context.RedirectUri, "expired", "true")
            : context.RedirectUri;
        context.Response.Redirect(redirectUri);
        return Task.CompletedTask;
    }
}