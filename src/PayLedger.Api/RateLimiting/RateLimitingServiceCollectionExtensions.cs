using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

using PayLedger.Api.Auth;

namespace PayLedger.Api.RateLimiting;

public static class RateLimitingServiceCollectionExtensions
{
    public static IServiceCollection AddPayLedgerRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<RateLimitingOptions>()
            .BindConfiguration(RateLimitingOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteProblemAsync;

            // Partitioned per user. Anonymous requests aren't limited here, so they reach authorization and get a 401.
            options.AddPolicy(RateLimitPolicies.MoneyMovement, context =>
            {
                var userId = context.User.FindFirstValue(PayLedgerClaims.Subject);
                if (userId is null)
                {
                    return RateLimitPartition.GetNoLimiter(string.Empty);
                }

                var limits = Limits(context);
                return RateLimitPartition.GetFixedWindowLimiter(userId, _ => FixedWindow(limits.MoneyMovementPermitLimit, limits.MoneyMovementWindow));
            });

            // Partitioned per client IP, because the caller isn't authenticated yet. Behind a proxy it is the address the
            // trusted proxies report (ADR 0019).
            options.AddPolicy(RateLimitPolicies.Token, context =>
            {
                var limits = Limits(context);
                var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(ip, _ => FixedWindow(limits.TokenPermitLimit, limits.TokenWindow));
            });
        });

        return services;
    }

    private static RateLimitingOptions Limits(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;

    private static FixedWindowRateLimiterOptions FixedWindow(int permitLimit, TimeSpan window) => new()
    {
        PermitLimit = permitLimit,
        Window = window,
        QueueLimit = 0,
    };

    private static async ValueTask WriteProblemAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var httpContext = context.HttpContext;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            httpContext.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        await httpContext.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests. Try again later.",
            },
        });
    }
}