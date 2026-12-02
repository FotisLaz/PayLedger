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
}