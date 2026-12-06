using System.Diagnostics;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Bff;

// The BFF's error answers. Built here rather than through IProblemDetailsService, so an API problem keeps the API's
// traceId instead of having it replaced.
public static class BffProblems
{
    public const string ContentType = "application/problem+json";

    public static IResult From(HttpContext context, int status, ApiProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return TypedResults.Json<object>(
            Create(context, status, problem.Title, problem.Detail, problem.TraceId, problem.Errors),
            contentType: ContentType,
            statusCode: status);
    }

    // For answers that have a status and no body yet: an anonymous call, an unknown /bff path or a bad query.
    public static Task WriteStatusAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var status = context.Response.StatusCode;
        var problem = Create(context, status, ReasonPhrases.GetReasonPhrase(status), null, null, null);
        return context.Response.WriteAsJsonAsync<object>(problem, options: null, contentType: ContentType);
    }

    private static ProblemDetails Create(
        HttpContext context, int status, string title, string? detail, string? traceId, IReadOnlyDictionary<string, string[]>? errors)
    {
        var problem = errors is { Count: > 0 }
            ? new HttpValidationProblemDetails(errors.ToDictionary(e => e.Key, e => e.Value))
            : new ProblemDetails();
        problem.Status = status;
        problem.Title = title;
        problem.Detail = detail;
        problem.Extensions["traceId"] = traceId ?? Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
        return problem;
    }
}