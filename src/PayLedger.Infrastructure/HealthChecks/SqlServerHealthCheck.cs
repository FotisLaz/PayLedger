using Microsoft.Extensions.Diagnostics.HealthChecks;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.HealthChecks;

public sealed class SqlServerHealthCheck(PayLedgerDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, "Cannot connect to SQL Server.");
    }
}