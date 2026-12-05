using System.ComponentModel.DataAnnotations;

namespace PayLedger.Api.Telemetry;

public sealed class TelemetryOptions
{
    public const string SectionName = "Telemetry";

    // How often each instance counts the outbox backlog for outbox_pending. Each count is one database query.
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan OutboxPendingInterval { get; init; } = TimeSpan.FromSeconds(15);
}