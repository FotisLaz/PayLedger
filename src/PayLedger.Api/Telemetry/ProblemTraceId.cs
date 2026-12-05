using System.Diagnostics;

namespace PayLedger.Api.Telemetry;

public static class ProblemTraceId
{
    // The trace id, so an error a client reports leads straight to its trace. TraceIdentifier is only the fallback:
    // it names the connection and request, and no trace backend knows it.
    public static string From(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Activity.Current is { } activity ? activity.TraceId.ToString() : context.TraceIdentifier;
    }
}