using System.Diagnostics;

namespace PayLedger.Web.Telemetry;

public static class UserActions
{
    // In a circuit, Activity.Current is the /_blazor connection's span, which isn't recorded and would also make
    // every click part of one trace as long as the tab. So an interactive action starts a trace of its own, and the
    // API call under it carries that trace on. During prerender the action is a child of the page request's span.
    public static Activity? Start(string name, bool interactive)
    {
        if (interactive)
        {
            Activity.Current = null;
        }

        return WebTelemetry.Source.StartActivity(name);
    }
}