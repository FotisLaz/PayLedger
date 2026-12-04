using System.ComponentModel.DataAnnotations;

namespace PayLedger.Api.RateLimiting;

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    [Range(1, int.MaxValue)]
    public int MoneyMovementPermitLimit { get; init; }

    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan MoneyMovementWindow { get; init; }

    [Range(1, int.MaxValue)]
    public int TokenPermitLimit { get; init; }

    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan TokenWindow { get; init; }
}