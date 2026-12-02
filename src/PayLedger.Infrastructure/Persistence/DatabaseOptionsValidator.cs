using Microsoft.Extensions.Options;

namespace PayLedger.Infrastructure.Persistence;

internal sealed class DatabaseOptionsValidator : IValidateOptions<DatabaseOptions>
{
    public ValidateOptionsResult Validate(string? name, DatabaseOptions options) =>
        options.SeedDemoData && string.IsNullOrWhiteSpace(options.DemoUserPassword)
            ? ValidateOptionsResult.Fail($"{DatabaseOptions.SectionName}:{nameof(DatabaseOptions.DemoUserPassword)} is required when demo data is seeded.")
            : ValidateOptionsResult.Success;
}