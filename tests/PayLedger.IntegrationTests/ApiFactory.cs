using System.Security.Cryptography;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using PayLedger.IntegrationTests.Support;

using Testcontainers.MsSql;

namespace PayLedger.IntegrationTests;

public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly MsSqlContainer _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest")
        .WithEnvironment("MSSQL_PID", "Developer")
        .Build();

    public TestClock Clock { get; } = new();

    public async ValueTask InitializeAsync() => await _sql.StartAsync(TestContext.Current.CancellationToken);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var connectionString = new SqlConnectionStringBuilder(_sql.GetConnectionString()) { InitialCatalog = "PayLedger" };

        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:ConnectionString", connectionString.ConnectionString);
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
        builder.UseSetting("Jwt:Issuer", "payledger-tests");
        builder.UseSetting("Jwt:Audience", "payledger-tests");
        builder.UseSetting("Jwt:SigningKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));

        // Tests share one rate limit partition per user and one for all token requests. RateLimitingTests lower these.
        builder.UseSetting("RateLimiting:MoneyMovementPermitLimit", "1000000");
        builder.UseSetting("RateLimiting:TokenPermitLimit", "1000000");

        // Tests run reconciliation themselves through ReconciliationJob.RunOnceAsync.
        builder.UseSetting("Reconciliation:Enabled", "false");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _sql.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Api";
}

// Reconciliation reports global counts, so these tests never run alongside another collection.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ReconciliationCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Reconciliation";
}