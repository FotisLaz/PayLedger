using System.Security.Cryptography;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using PayLedger.IntegrationTests.Support;

using Testcontainers.MsSql;

using WireMock.Server;

namespace PayLedger.IntegrationTests;

public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private MsSqlContainer? _sql;

    public TestClock Clock { get; } = new();

    // Stands in for the card provider. It accepts every charge; ProviderResilienceTests start their own for failures.
    public WireMockServer Provider { get; } = TestProvider.Start();

    public string WebhookSecret { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    public async ValueTask InitializeAsync()
    {
        TestProvider.AcceptCharges(Provider);
        _sql = await SqlServerStartup.StartAsync(
            () => new MsSqlBuilder(SqlServerStartup.Image).WithEnvironment("MSSQL_PID", "Developer").Build(),
            TestContext.Current.TestCollection?.TestCollectionDisplayName ?? "unknown",
            SqlServerStartup.ReportToStepSummary,
            TestContext.Current.CancellationToken);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var connectionString = new SqlConnectionStringBuilder(_sql!.GetConnectionString()) { InitialCatalog = "PayLedger" };

        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:ConnectionString", connectionString.ConnectionString);
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");

        // The retrying strategy is the real one. Only its waits are short.
        builder.UseSetting("Database:MaxRetryCount", "3");
        builder.UseSetting("Database:MaxRetryDelay", "00:00:00.020");
        builder.UseSetting("Jwt:Issuer", "payledger-tests");
        builder.UseSetting("Jwt:Audience", "payledger-tests");
        builder.UseSetting("Jwt:SigningKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));

        // Tests share one rate limit partition per user and one for all token requests. RateLimitingTests lower these.
        builder.UseSetting("RateLimiting:MoneyMovementPermitLimit", "1000000");
        builder.UseSetting("RateLimiting:TokenPermitLimit", "1000000");

        // Tests run reconciliation themselves through ReconciliationJob.RunOnceAsync.
        builder.UseSetting("Reconciliation:Enabled", "false");

        // Tests run deposit recovery themselves through DepositRecoveryWorker.RunOnceAsync and move TestClock past
        // MinAge (5 minutes) and NotFoundGrace (15 minutes) instead of waiting.
        builder.UseSetting("DepositRecovery:Enabled", "false");

        // Tests run the dispatcher themselves through OutboxDispatcher.RunOnceAsync and move TestClock past each
        // backoff instead of waiting. Test subscribers are WireMock servers on localhost, so only localhost is
        // allowlisted; 127.0.0.1 stays blocked, which the private address tests rely on.
        builder.UseSetting("Outbox:Enabled", "false");
        builder.UseSetting("Outbox:MaxAttempts", "3");
        builder.UseSetting("Outbox:RetryBaseDelay", "00:00:10");
        builder.UseSetting("Outbox:RetryMaxDelay", "00:05:00");
        builder.UseSetting("Outbox:ClaimLease", "00:01:00");
        builder.UseSetting("Outbox:DeliveryTimeout", "00:00:01");
        builder.UseSetting("Webhooks:InsecureHostAllowlist:0", "localhost");

        // Short delays keep the provider tests fast. ProviderResilienceTests tighten the timeouts per host.
        builder.UseSetting("Provider:BaseUrl", Provider.Url);
        builder.UseSetting("Provider:WebhookSecret", WebhookSecret);
        builder.UseSetting("Provider:Resilience:AttemptTimeout:Timeout", "00:00:01");
        builder.UseSetting("Provider:Resilience:TotalRequestTimeout:Timeout", "00:00:05");
        builder.UseSetting("Provider:Resilience:Retry:MaxRetryAttempts", "2");
        builder.UseSetting("Provider:Resilience:Retry:Delay", "00:00:00.010");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Provider.Dispose();
        if (_sql is not null)
        {
            await _sql.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Api";
}

// The dispatcher works on every pending message in its database, so outbox tests get a database of their own.
[CollectionDefinition(Name)]
public sealed class OutboxCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Outbox";
}

// 100,000 finished outbox rows in a database of their own, so the other outbox tests don't pay for them.
[CollectionDefinition(Name)]
public sealed class LargeOutboxCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "LargeOutbox";
}

// Reconciliation reports global counts, so these tests never run alongside another collection.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ReconciliationCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Reconciliation";
}

// The recovery worker claims every due Pending deposit in its database, so its tests get a database of their own.
[CollectionDefinition(Name)]
public sealed class DepositRecoveryCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "DepositRecovery";
}

// 100,000 finished deposits in a database of their own, so the other recovery tests don't pay for them.
[CollectionDefinition(Name)]
public sealed class LargeDepositsCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "LargeDeposits";
}

// The provider report reads every deposit in its window, so its tests get a database of their own.
[CollectionDefinition(Name)]
public sealed class ProviderReconciliationCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "ProviderReconciliation";
}