using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

using PayLedger.Core.Idempotency;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.HealthChecks;
using PayLedger.Infrastructure.History;
using PayLedger.Infrastructure.Idempotency;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Provider;
using PayLedger.Infrastructure.Reconciliation;
using PayLedger.Infrastructure.Users;
using PayLedger.Infrastructure.Webhooks;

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
        services.AddScoped<OutboxWriter>();
        services.AddProviderClient();
        services.AddWebhookSubscriptions();

        services.AddHealthChecks()
            .AddCheck<SqlServerHealthCheck>("sqlserver", tags: [ReadyTag]);

        return services;
    }

    private static void AddWebhookSubscriptions(this IServiceCollection services)
    {
        services.AddOptions<WebhookOptions>()
            .BindConfiguration(WebhookOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<WebhookOptions>, WebhookOptionsValidator>();
        services.AddSingleton<SubscriberUrlPolicy>();
    }

    private static void AddProviderClient(this IServiceCollection services)
    {
        services.AddOptions<ProviderOptions>()
            .BindConfiguration(ProviderOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => o.BaseUrl is { IsAbsoluteUri: true }, $"{ProviderOptions.SectionName}:{nameof(ProviderOptions.BaseUrl)} must be an absolute URL.")
            .ValidateOnStart();

        var resilience = services
            .AddHttpClient<ProviderClient>((sp, client) => client.BaseAddress = sp.GetRequiredService<IOptions<ProviderOptions>>().Value.BaseUrl)
            .AddStandardResilienceHandler();
        resilience.Configure((options, sp) =>
            sp.GetRequiredService<IConfiguration>().GetSection(ProviderOptions.ResilienceSectionName).Bind(options));

        // A deposit holds its idempotency claim while it waits for the provider. If the provider call could outlast the
        // lease, a retry would take the claim over while the first request is still waiting.
        services.AddOptions<HttpStandardResilienceOptions>(resilience.PipelineName)
            .Validate(
                o => o.TotalRequestTimeout.Timeout < IdempotencyRecord.Lease,
                $"The provider's total request timeout must be shorter than the {IdempotencyRecord.Lease.TotalSeconds:0} second idempotency lease.")
            .ValidateOnStart();
    }
}