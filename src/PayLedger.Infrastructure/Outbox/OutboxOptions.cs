using System.ComponentModel.DataAnnotations;

using PayLedger.Core.Outbox;

namespace PayLedger.Infrastructure.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public bool Enabled { get; init; } = true;

    [Range(typeof(TimeSpan), "00:00:00.050", "00:01:00")]
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    [Range(1, 500)]
    public int BatchSize { get; init; } = 20;

    // How long a claimed message or delivery belongs to one dispatcher. Startup checks it covers a whole send.
    [Range(typeof(TimeSpan), "00:00:02", "01:00:00")]
    public TimeSpan ClaimLease { get; init; } = TimeSpan.FromSeconds(60);

    [Range(1, 100)]
    public int MaxAttempts { get; init; } = 10;

    [Range(typeof(TimeSpan), "00:00:00.001", "01:00:00")]
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(10);

    [Range(typeof(TimeSpan), "00:00:00.001", "1.00:00:00")]
    public TimeSpan RetryMaxDelay { get; init; } = TimeSpan.FromHours(1);

    // The only timeout on a delivery attempt. Retries are the dispatcher's job, not the HTTP client's. Capped below the
    // host's 30 second default shutdown timeout, because sends already started finish during shutdown.
    [Range(typeof(TimeSpan), "00:00:00.100", "00:00:20")]
    public TimeSpan DeliveryTimeout { get; init; } = TimeSpan.FromSeconds(10);

    // A method, not a property: DataAnnotations validation reads every property, and this one throws on invalid values
    // before the validator can report them.
    public DeliveryRetryPolicy RetryPolicy() => new(MaxAttempts, RetryBaseDelay, RetryMaxDelay);
}