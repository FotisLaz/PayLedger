using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PayLedger.Infrastructure.Persistence;

// "dotnet PayLedger.Api.dll migrate": applies the migrations and the demo data and exits. In Azure a job runs it before
// each deploy, with an identity that may change the schema. The API's own identity may not (ADR 0017).
public sealed class DatabaseMigrator(
    PayLedgerDbContext db, DevDataSeeder seeder, IOptions<DatabaseOptions> options, ILogger<DatabaseMigrator> logger)
{
    public const string Command = "migrate";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // EF Core creates a missing database, and on Azure that would be a paid one. This fails instead. EF Core opens the
        // connection inside its execution strategy, so this also waits for a paused database to resume.
        await db.Database.OpenConnectionAsync(cancellationToken);
        await db.Database.CloseConnectionAsync();

        await db.Database.MigrateAsync(cancellationToken);

        var settings = options.Value;
        if (settings.ApiUserName is { } userName && settings.ApiUserClientId is { } clientId)
        {
            await db.Database.ExecuteSqlRawAsync(ApiDatabaseUser.CreateScript(userName, clientId), cancellationToken);
        }

        if (settings.SeedDemoData)
        {
            await seeder.SeedAsync(cancellationToken);
            await seeder.SyncDemoUsersAsync(cancellationToken);
        }

        await seeder.SeedDemoSubscriberAsync(cancellationToken);
        logger.LogInformation("The database is migrated and its demo data is up to date");
    }
}