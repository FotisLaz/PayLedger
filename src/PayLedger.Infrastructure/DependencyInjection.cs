using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.HealthChecks;
using PayLedger.Infrastructure.History;
using PayLedger.Infrastructure.Idempotency;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Reconciliation;
using PayLedger.Infrastructure.Users;

namespace PayLedger.Infrastructure;

public static class DependencyInjection
{
    public const string ReadyTag = "ready";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddOptions<DatabaseOptions>()
            .BindConfiguration(DatabaseOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();

        services.AddDbContext<PayLedgerDbContext>((sp, options) =>
            options.UseSqlServer(sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString));

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<DevDataSeeder>();
        services.AddScoped<AccountQueries>();
        services.AddScoped<HistoryQueries>();
        services.AddScoped<LedgerReconciler>();
        services.AddScoped<UserQueries>();
        services.AddScoped<IdempotencyStore>();
        services.AddScoped<SettlementAccounts>();
        services.AddScoped<DepositQueries>();

        services.AddHealthChecks()
            .AddCheck<SqlServerHealthCheck>("sqlserver", tags: [ReadyTag]);

        return services;
    }
}