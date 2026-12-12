using System.Data.Common;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.HealthChecks;

// Opens the connection directly. Through EF Core, the retrying execution strategy would hold a failing check for about
// a minute, longer than any probe waits.
public sealed class SqlServerHealthCheck(PayLedgerDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var connection = db.Database.GetDbConnection();
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (DbException)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "Cannot connect to SQL Server.");
        }
    }
}