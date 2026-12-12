using System.Diagnostics;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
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

using Polly;

namespace PayLedger.Infrastructure;

public static class DependencyInjection
{
    public const string ReadyTag = "ready";

    private static readonly TimeSpan WebhookConnectTimeout = TimeSpan.FromSeconds(5);

    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddOptions<DatabaseOptions>()
            .BindConfiguration(DatabaseOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();

        // EF Core logs a failed command or save at Error with SQL Server's message, which can hold row values: a
        // replayed Idempotency-Key is a duplicate key, and its value is in the message. Callers either handle these
        // errors or log them themselves without the message, so EF's own copy goes to Debug.
        services.AddDbContext<PayLedgerDbContext>((sp, options) =>
        {
            var database = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            options
                .UseSqlServer(database.ConnectionString, sql => sql.EnableRetryOnFailure(
                    database.MaxRetryCount, database.MaxRetryDelay, errorNumbersToAdd: null))
                .ConfigureWarnings(w => w.Log(
                    (CoreEventId.SaveChangesFailed, LogLevel.Debug),
                    (RelationalEventId.CommandError, LogLevel.Debug)));
        });

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<DevDataSeeder>();
        services.AddScoped<DatabaseMigrator>();
        services.AddScoped<AccountQueries>();
        services.AddScoped<HistoryQueries>();
        services.AddScoped<LedgerReconciler>();
        services.AddScoped<ProviderReconciler>();
        services.AddScoped<UserQueries>();
        services.AddScoped<IdempotencyStore>();
        services.AddScoped<SettlementAccounts>();
        services.AddScoped<DepositQueries>();
        services.AddProviderClient();
        services.AddWebhookSubscriptions();
        services.AddOutbox();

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
        services.AddSingleton<BlockedAddressConnector>();
    }

    private static void AddOutbox(this IServiceCollection services)
    {
        services.AddOptions<OutboxOptions>()
            .BindConfiguration(OutboxOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => o.RetryMaxDelay >= o.RetryBaseDelay, $"{OutboxOptions.SectionName}:{nameof(OutboxOptions.RetryMaxDelay)} must be at least the base delay.")
            // A batch is sent concurrently, so it takes about one delivery timeout. The lease has to outlast it, or
            // another instance would claim the same deliveries while they are still being sent.
            .Validate(
                o => o.ClaimLease >= 2 * o.DeliveryTimeout,
                $"{OutboxOptions.SectionName}:{nameof(OutboxOptions.ClaimLease)} must be at least twice the delivery timeout.")
            .ValidateOnStart();

        services.AddScoped<OutboxWriter>();
        services.AddScoped<OutboxStore>();

        // No standard resilience handler: the dispatcher's backoff is the only retry, and a circuit breaker shared by
        // every subscriber would let one bad subscriber stop deliveries to all of them. Only a per-attempt timeout.
        services.AddHttpClient<WebhookClient>()
            .ConfigurePrimaryHttpMessageHandler(sp => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectTimeout = WebhookConnectTimeout,
                ConnectCallback = sp.GetRequiredService<BlockedAddressConnector>().ConnectAsync,
                // Subscribers are third parties: our trace context stays with us. Webhook-Id is their correlation handle.
                ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator(),
            })
            .RedactLoggedHeaders(_ => true)
            .AddResilienceHandler("webhook-delivery", (pipeline, context) =>
                pipeline.AddTimeout(context.ServiceProvider.GetRequiredService<IOptions<OutboxOptions>>().Value.DeliveryTimeout));
    }

    private static void AddProviderClient(this IServiceCollection services)
    {
        services.AddOptions<ProviderOptions>()
            .BindConfiguration(ProviderOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => o.BaseUrl is { IsAbsoluteUri: true }, $"{ProviderOptions.SectionName}:{nameof(ProviderOptions.BaseUrl)} must be an absolute URL.")
            .Validate(
                o => o.BaseUrl is not { IsAbsoluteUri: true } || o.BaseUrl.AbsolutePath.EndsWith('/'),
                $"{ProviderOptions.SectionName}:{nameof(ProviderOptions.BaseUrl)} must end with \"/\", or relative paths such as \"charges\" replace its last segment.")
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

        services.AddOptions<DepositRecoveryOptions>()
            .BindConfiguration(DepositRecoveryOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DepositRecoveryOptions>>(sp => new DepositRecoveryOptionsValidator(
            sp.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>(), resilience.PipelineName));
        services.AddScoped<DepositRecoveryStore>();
    }
}