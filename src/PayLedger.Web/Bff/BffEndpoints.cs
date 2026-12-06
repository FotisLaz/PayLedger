using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Diagnostics;

using PayLedger.Web.Client.Api;
using PayLedger.Web.Client.History;

namespace PayLedger.Web.Bff;

// Backend for the account page while it runs in WebAssembly (ADR 0012). The browser calls these with the session
// cookie; the Web app calls the API with the token from the session store. Only the DTOs and ProblemDetails go back.
public static class BffEndpoints
{
    public const string Prefix = "/bff";

    public static bool IsBffRequest(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Request.Path.StartsWithSegments(Prefix, StringComparison.OrdinalIgnoreCase);
    }

    // Every /bff answer is JSON and never cached. An error without a body gets a ProblemDetails instead of the HTML
    // status page, and an anonymous call gets 401 instead of a redirect (see AddDashboardAuth): fetch would follow
    // the redirect and hand the page the login form. Runs inside UseWhen, after the pages' status pages.
    public static IApplicationBuilder UseBffResponses(this IApplicationBuilder app)
    {
        app.Use((context, next) =>
        {
            // The pages' re-executing status pages stay outside this branch, because a branch has no routing to
            // re-execute into (postmortem 2026-12-06). Here they're switched off for /bff.
            if (context.Features.Get<IStatusCodePagesFeature>() is { } pages)
            {
                pages.Enabled = false;
            }

            // On starting, so it also wins over the no-cache that signing out sets.
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return next(context);
        });
        app.UseStatusCodePages(context => BffProblems.WriteStatusAsync(context.HttpContext));
        return app;
    }

    public static IEndpointRouteBuilder MapBff(this IEndpointRouteBuilder endpoints)
    {
        var bff = endpoints.MapGroup(Prefix)
            .RequireAuthorization()
            .AddEndpointFilter(UseCookieUser);

        bff.MapGet("accounts/{accountId:guid}", async (Guid accountId, IHistoryClient history, HttpContext context) =>
            await AnswerAsync(context, await history.GetAccountAsync(accountId, context.RequestAborted)));

        bff.MapGet("accounts/{accountId:guid}/history", async (Guid accountId, string? cursor, int limit, IHistoryClient history, HttpContext context) =>
            await AnswerAsync(context, await history.GetHistoryAsync(accountId, cursor, limit, context.RequestAborted)));

        return endpoints;
    }

    // ApiSession reads the user from AuthenticationStateProvider. Blazor sets that for its own requests; for a plain
    // endpoint nothing does, so the cookie's user is passed on here. Skipping it would leave ApiSession anonymous:
    // the API would answer 401 and the BFF would sign every user out. So a provider that can't take it is an error.
    private static ValueTask<object?> UseCookieUser(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (context.RequestServices.GetRequiredService<AuthenticationStateProvider>() is not IHostEnvironmentAuthenticationStateProvider host)
        {
            throw new InvalidOperationException(
                $"The BFF needs an {nameof(AuthenticationStateProvider)} that implements {nameof(IHostEnvironmentAuthenticationStateProvider)}.");
        }

        host.SetAuthenticationState(Task.FromResult(new AuthenticationState(context.User)));
        return next(invocation);
    }

    private static async Task<IResult> AnswerAsync<T>(HttpContext context, ApiResult<T> result)
    {
        if (result.Problem is null && result.Value is { } value)
        {
            return TypedResults.Ok(value);
        }

        // The API no longer takes the session's token. Signing out removes the session from the store too, so the
        // page's reload lands on the login page.
        if (result.IsUnauthorized)
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return BffProblems.From(context, StatusCodes.Status401Unauthorized, ApiProblem.SessionEnded());
        }

        // No usable answer from the API: the Web app is the gateway that failed, so 502 with its own trace id.
        return result is { Problem: { } problem, StatusCode: { } status }
            ? BffProblems.From(context, status, problem)
            : BffProblems.From(context, StatusCodes.Status502BadGateway, result.Problem ?? ApiProblem.Unreadable());
    }
}