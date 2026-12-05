using System.Diagnostics;

namespace PayLedger.Api.Telemetry;

public static class PayLedgerTelemetry
{
    public const string ServiceName = "payledger-api";
    public const string SourceName = "PayLedger.Api";

    public static readonly ActivitySource Source = new(SourceName);
}