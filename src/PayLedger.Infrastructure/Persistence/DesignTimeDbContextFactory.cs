using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PayLedger.Infrastructure.Persistence;

internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<PayLedgerDbContext>
{
    public const string ConnectionStringVariable = "PAYLEDGER_DESIGN_CONNECTION";

    // "migrations add" never opens a connection, so the fallback needs no credentials.
    private const string FallbackConnectionString = "Server=localhost;Database=PayLedger;TrustServerCertificate=True";

    public PayLedgerDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable) ?? FallbackConnectionString;
        var options = new DbContextOptionsBuilder<PayLedgerDbContext>().UseSqlServer(connectionString).Options;
        return new PayLedgerDbContext(options);
    }
}