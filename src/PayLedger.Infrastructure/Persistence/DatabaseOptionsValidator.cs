using Microsoft.Extensions.Options;

namespace PayLedger.Infrastructure.Persistence;

internal sealed class DatabaseOptionsValidator : IValidateOptions<DatabaseOptions>
{
    public ValidateOptionsResult Validate(string? name, DatabaseOptions options)
    {
        if (options.SeedDemoData && string.IsNullOrWhiteSpace(options.DemoUserPassword))
        {
            return ValidateOptionsResult.Fail(
                $"{DatabaseOptions.SectionName}:{nameof(DatabaseOptions.DemoUserPassword)} is required when demo data is seeded.");
        }

        return options.ApiUserName is null == options.ApiUserClientId is null
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"{DatabaseOptions.SectionName}:{nameof(DatabaseOptions.ApiUserName)} and {nameof(DatabaseOptions.ApiUserClientId)} must be set together.");
    }
}