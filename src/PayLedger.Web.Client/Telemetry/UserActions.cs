using System.Diagnostics;

namespace PayLedger.Web.Client.Telemetry;

// Only System.Diagnostics, because this also runs in WebAssembly. Nothing listens there, so StartActivity returns null.
public static class UserActions
{
    public const string SourceName = "PayLedger.Web";

    public static readonly ActivitySource Source = new(SourceName);

    // In a circuit, Activity.Current is the /_blazor connection's span, which isn't recorded and would also make
    // every click part of one trace as long as the tab. So an interactive action starts a trace of its own, and the
    // API call under it carries that trace on. During prerender the action is a child of the page request's span.
    public static Activity? Start(string name, bool interactive)
    {
        if (interactive)
        {
            Activity.Current = null;
        }

        return Source.StartActivity(name);
    }
}