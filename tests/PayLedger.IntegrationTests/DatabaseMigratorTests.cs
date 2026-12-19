using System.Globalization;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Core.Users;
using PayLedger.Infrastructure;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// What "dotnet PayLedger.Api.dll migrate" does, each test on a database of its own.
[Collection(ApiCollection.Name)]
public class DatabaseMigratorTests(ApiFactory factory)
{
    private const string Subscriber = "http://localhost:9/subscriber";
    private const string FirstSecret = "first-subscriber-secret-with-40-characters";
    private const string SecondSecret = "second-subscriber-secret-with-41-characters";

    private readonly string _database = $"Migrate_{Guid.NewGuid():N}";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_fails_on_a_missing_database_instead_of_creating_it()
    {
        await using var host = WithDatabase("first-password", FirstSecret);

        await Assert.ThrowsAnyAsync<Exception>(() => host.MigrateAndSeedAsync(_ct));

        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*) FROM sys.databases WHERE name = '{_database}'"));
    }

    // After idle, the deploy's migrate job is what wakes the database up, and it has no second run. On Azure its connect
    // timeout covers the resume (ADR 0022); this covers a 40613 that EF retries.
    [Fact]
    public async Task Migrate_waits_for_a_paused_database_to_resume()
    {
        await ScalarAsync($"CREATE DATABASE [{_database}]; SELECT 0");
        var faults = new FaultInjector();
        faults.OnConnect(() => faults.Fired < 2 ? SqlFailures.Create(SqlFailures.DatabasePaused) : null);
        await using var host = WithDatabase("first-password", FirstSecret, faults, retries: 2);

        await host.MigrateAndSeedAsync(_ct);

        Assert.Equal(2, faults.Fired);
        await using var scope = host.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>().Database.GetPendingMigrationsAsync(_ct));
    }

    // Azure SQL stores an application's id as SQL Server casts it to binary. SQL Server itself has to agree with our
    // byte order, because Azure doesn't check the id and a wrong one only shows up as a login that fails.
    [Fact]
    public async Task Api_user_sid_has_the_byte_order_of_sql_server()
    {
        var clientId = Guid.Parse("01234567-89ab-cdef-1032-547698badcfe");
        await using var connection = new SqlConnection(ConnectionString("master"));
        await connection.OpenAsync(_ct);
        await using var command = new SqlCommand(
            $"SELECT CONVERT(varchar(34), CAST(CAST('{clientId}' AS uniqueidentifier) AS varbinary(16)), 1)", connection);

        var sid = (string)(await command.ExecuteScalarAsync(_ct))!;

        Assert.Equal("0x67452301AB89EFCD1032547698BADCFE", sid);
        Assert.Contains($"WITH SID = {sid}, TYPE = E;", ApiDatabaseUser.CreateScript("payledger-api", clientId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migrate_creates_the_schema_and_the_demo_data_once()
    {
        await ScalarAsync($"CREATE DATABASE [{_database}]; SELECT 0");
        await using var host = WithDatabase("first-password", FirstSecret);

        await host.MigrateAndSeedAsync(_ct);
        await host.MigrateAndSeedAsync(_ct);

        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(_ct));
        Assert.Equal(["admin", "alice", "bob", "smoke"], await db.Users.OrderBy(u => u.UserName).Select(u => u.UserName).ToListAsync(_ct));
        Assert.Equal(6, await db.Accounts.CountAsync(_ct));
        Assert.Single(await db.WebhookSubscriptions.ToListAsync(_ct));
    }

    [Fact]
    public async Task Migrate_gives_the_demo_users_and_the_subscriber_their_rotated_secrets()
    {
        await ScalarAsync($"CREATE DATABASE [{_database}]; SELECT 0");
        await using (var before = WithDatabase("first-password", FirstSecret))
        {
            await before.MigrateAndSeedAsync(_ct);
        }

        await using var after = WithDatabase("second-password", SecondSecret);
        await after.MigrateAndSeedAsync(_ct);

        await using var scope = after.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var users = await db.Users.ToListAsync(_ct);
        Assert.Equal(4, users.Count);
        Assert.All(users, u => Assert.True(PasswordHasher.Verify("second-password", u.PasswordHash)));
        Assert.All(users, u => Assert.False(PasswordHasher.Verify("first-password", u.PasswordHash)));
        Assert.Equal(SecondSecret, (await db.WebhookSubscriptions.SingleAsync(_ct)).Secret);
    }

    // The services without the web host, because the command exits before the host starts.
    private ServiceProvider WithDatabase(
        string password, string subscriberSecret, FaultInjector? faults = null, int retries = 1) => new ServiceCollection()
        .AddLogging()
        .AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = ConnectionString(_database),
                ["Database:MaxRetryCount"] = retries.ToString(CultureInfo.InvariantCulture),
                ["Database:SeedDemoData"] = "true",
                ["Database:DemoUserPassword"] = password,
                ["Webhooks:InsecureHostAllowlist:0"] = "localhost",
                ["Webhooks:DemoSubscriber:Url"] = Subscriber,
                ["Webhooks:DemoSubscriber:Secret"] = subscriberSecret,
            })
            .Build())
        .AddInfrastructure()
        .ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults?.Interceptors ?? []))
        .BuildServiceProvider();

    private string ConnectionString(string database) =>
        new SqlConnectionStringBuilder(factory.Services.GetRequiredService<IConfiguration>()["Database:ConnectionString"])
        {
            InitialCatalog = database,
        }.ConnectionString;

    private async Task<int> ScalarAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString("master"));
        await connection.OpenAsync(_ct);
        await using var command = new SqlCommand(sql, connection);
        return (int)(await command.ExecuteScalarAsync(_ct))!;
    }
}