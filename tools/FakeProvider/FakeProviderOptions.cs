using System.ComponentModel.DataAnnotations;

namespace FakeProvider;

public sealed class FakeProviderOptions
{
    public const string SectionName = "FakeProvider";

    // Share of POST /charges answered with 503 before anything is stored.
    [Range(0.0, 1.0)]
    public double FailureRate { get; init; }

    // Share of charges reported as charge.failed instead of charge.succeeded.
    [Range(0.0, 1.0)]
    public double DeclineRate { get; init; }

    // Added after the charge is stored, so a client that times out can lose the response to a charge that exists.
    [Range(typeof(TimeSpan), "00:00:00", "00:01:00")]
    public TimeSpan Latency { get; init; }

    [Range(typeof(TimeSpan), "00:00:00", "00:10:00")]
    public TimeSpan WebhookDelay { get; init; } = TimeSpan.FromSeconds(2);
}