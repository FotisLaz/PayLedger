using System.Diagnostics;

using Microsoft.AspNetCore.Http;

using PayLedger.Api.Telemetry;

namespace PayLedger.UnitTests.Telemetry;

public class ProblemTraceIdTests
{
    [Fact]
    public void Trace_id_is_the_current_activity_trace_id()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "connection:1" };
        using var activity = new Activity("request").SetIdFormat(ActivityIdFormat.W3C).Start();

        Assert.Equal(activity.TraceId.ToString(), ProblemTraceId.From(context));
    }

    [Fact]
    public void Trace_id_falls_back_to_the_trace_identifier_without_an_activity()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "connection:1" };
        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            Assert.Equal("connection:1", ProblemTraceId.From(context));
        }
        finally
        {
            Activity.Current = previous;
        }
    }
}