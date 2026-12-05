using Microsoft.AspNetCore.Hosting;

namespace PayLedger.IntegrationTests.Support;

public static class UnreachableDatabase
{
    // Nothing listens on port 1, so every command fails with a real SqlException, which the fault injector can't make.
    public static IWebHostBuilder UseUnreachableDatabase(this IWebHostBuilder builder) => builder
        .UseSetting(
            "Database:ConnectionString",
            "Server=127.0.0.1,1;Database=PayLedger;User Id=sa;Password=unused;Connect Timeout=2;TrustServerCertificate=True")
        .UseSetting("Database:ApplyMigrationsOnStartup", "false");
}