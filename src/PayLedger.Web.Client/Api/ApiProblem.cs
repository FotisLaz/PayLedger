using System.Diagnostics;
using System.Text.Json;

namespace PayLedger.Web.Client.Api;

// What the dashboard shows for a failed call: the API's ProblemDetails title, detail, field errors and traceId.
// Exceptions and stack traces never end up here.
public sealed record ApiProblem(int? Status, string Title, string? Detail, string? TraceId, IReadOnlyDictionary<string, string[]> Errors)
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrors = new Dictionary<string, string[]>();

    // No answer at all, so the trace id is the dashboard's own. The failed call can still be found by it.
    public static ApiProblem Unavailable() =>
        new(null, "The PayLedger API isn't answering.", "Try again in a moment.", CurrentTraceId(), NoErrors);

    // The page runs in WebAssembly and got no answer from the Web app itself.
    public static ApiProblem DashboardUnavailable() =>
        new(null, "The dashboard server isn't answering.", "Try again in a moment.", CurrentTraceId(), NoErrors);

    public static ApiProblem Unreadable() =>
        new(null, "The PayLedger API sent an answer the dashboard can't read.", null, CurrentTraceId(), NoErrors);

    public static ApiProblem SessionEnded() => new(401, "Your session has expired.", null, null, NoErrors);

    public static ApiProblem Parse(int status, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && String(root, "title") is { } title)
            {
                return new ApiProblem(status, title, String(root, "detail"), String(root, "traceId"), FieldErrors(root));
            }
        }
        catch (JsonException)
        {
        }

        return new ApiProblem(status, $"The PayLedger API answered {status}.", null, null, NoErrors);
    }

    private static string? CurrentTraceId() => Activity.Current?.TraceId.ToString();

    private static string? String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IReadOnlyDictionary<string, string[]> FieldErrors(JsonElement root)
    {
        if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Object)
        {
            return NoErrors;
        }

        return errors.EnumerateObject()
            .Where(field => field.Value.ValueKind == JsonValueKind.Array)
            .ToDictionary(
                field => field.Name,
                field => field.Value.EnumerateArray()
                    .Where(message => message.ValueKind == JsonValueKind.String)
                    .Select(message => message.GetString()!)
                    .ToArray());
    }
}