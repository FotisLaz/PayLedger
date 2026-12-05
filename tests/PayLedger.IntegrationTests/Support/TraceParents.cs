using System.Diagnostics;

namespace PayLedger.IntegrationTests.Support;

public static class TraceParents
{
    public const string Header = "traceparent";

    // Sends a fresh, sampled trace context with every request from the client, so the test can find its spans.
    public static ActivityTraceId StartTrace(this HttpClient client)
    {
        var traceId = ActivityTraceId.CreateRandom();
        client.DefaultRequestHeaders.Remove(Header);
        client.DefaultRequestHeaders.Add(Header, $"00-{traceId}-{ActivitySpanId.CreateRandom()}-01");
        return traceId;
    }
}