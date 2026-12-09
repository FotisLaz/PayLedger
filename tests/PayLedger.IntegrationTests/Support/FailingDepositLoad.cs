using System.Data.Common;

using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PayLedger.IntegrationTests.Support;

// Fails the tracked load of whichever of the given deposits is applied first, once, the way a dropped connection
// would. Every other command goes through. It matches on the command's parameters, so other Pending deposits in the
// same database aren't affected, and every deposit applied after it shows whether the run carried on.
public sealed class FailingDepositLoad(IReadOnlyCollection<Guid> depositIds) : DbCommandInterceptor
{
    private int _failed;

    public Guid? FailedDeposit { get; private set; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("FROM [Deposits] AS [d]", StringComparison.Ordinal)
            && command.CommandText.Contains("[RowVersion]", StringComparison.Ordinal)
            && command.Parameters.Cast<DbParameter>().FirstOrDefault(p => p.Value is Guid id && depositIds.Contains(id)) is { } match
            && Interlocked.Exchange(ref _failed, 1) == 0)
        {
            FailedDeposit = (Guid)match.Value!;
            throw new SimulatedDatabaseFailure();
        }

        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}