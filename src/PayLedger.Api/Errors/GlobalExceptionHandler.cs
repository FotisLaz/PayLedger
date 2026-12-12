using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Api.Errors;

public sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    private const string DatabaseRetryAfterSeconds = "5";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (SqlErrors.IsUnavailable(exception))
        {
            return await DatabaseUnavailableAsync(httpContext, exception);
        }

        logger.LogError(exception, "Unhandled exception for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "An unexpected error occurred.",
            },
        });
    }

    private async Task<bool> DatabaseUnavailableAsync(HttpContext httpContext, Exception exception)
    {
        logger.LogError(
            "The database was unavailable for {Method} {Path}: {ErrorType} (SQL error {SqlError})",
            httpContext.Request.Method,
            httpContext.Request.Path,
            exception.GetType().Name,
            SqlErrors.ErrorNumber(exception));

        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        httpContext.Response.Headers.RetryAfter = DatabaseRetryAfterSeconds;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Type = ProblemTypes.DatabaseUnavailable,
                Title = "The database isn't available right now.",
                Detail = SqlErrors.IsFreeLimitReached(exception)
                    ? "The database's free allowance for this month is used up. It's back on the 1st of next month."
                    : "Try again in a moment, with the same Idempotency-Key if the request had one.",
            },
        });
    }
}