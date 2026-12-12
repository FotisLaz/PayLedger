using System.ComponentModel.DataAnnotations;

namespace PayLedger.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    [Required]
    public string ConnectionString { get; init; } = string.Empty;

    public bool ApplyMigrationsOnStartup { get; init; }

    public bool SeedDemoData { get; init; }

    public string? DemoUserPassword { get; init; }

    // The database user the migrate command creates for the API's managed identity. Only the Azure job sets them.
    [RegularExpression("^[A-Za-z0-9-]+$")]
    public string? ApiUserName { get; init; }

    public Guid? ApiUserClientId { get; init; }

    // How often, and with how long a wait at most, a failed connection or a transient Azure SQL error is retried.
    // Retrying itself can't be switched off: code that only works without it would then pass its tests.
    [Range(1, 20)]
    public int MaxRetryCount { get; init; } = 6;

    [Range(typeof(TimeSpan), "00:00:00.001", "00:01:00")]
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);
}