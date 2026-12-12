using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace PayLedger.Infrastructure.Persistence;

public static class SqlErrors
{
    private const int UniqueConstraintViolation = 2627;
    private const int UniqueIndexViolation = 2601;
    private const int DeadlockVictim = 1205;
    private const int ClientTimeout = -2;

    // Azure SQL's free offer: the month's allowance is used up and the database stays paused until the 1st.
    private const int FreeLimitReached = 42119;

    // From this severity on, SQL Server closes the connection. SqlClient uses it for a connection it couldn't open too.
    private const byte ConnectionLostSeverity = 20;

    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: UniqueConstraintViolation or UniqueIndexViolation };

    public static bool IsDeadlock(Exception exception) => FindSqlException(exception) is { Number: DeadlockVictim };

    public static bool IsFreeLimitReached(Exception exception) => FindSqlException(exception) is { Number: FreeLimitReached };

    // The database didn't answer, as opposed to answering with an error. The caller can try the same thing again later.
    public static bool IsUnavailable(Exception exception) =>
        Find<RetryLimitExceededException>(exception) is not null
        || FindSqlException(exception) is { Number: FreeLimitReached or ClientTimeout } or { Class: >= ConnectionLostSeverity };

    // SQL Server's message text can carry row values, such as the key of a duplicate row, so a log describes a SQL
    // failure by its error number instead of attaching the exception. Null when the failure didn't come from SQL Server.
    public static int? ErrorNumber(Exception exception) => FindSqlException(exception)?.Number;

    // EF Core wraps errors it considers transient, so the SqlException can be a few levels down.
    private static SqlException? FindSqlException(Exception exception) => Find<SqlException>(exception);

    private static TException? Find<TException>(Exception exception)
        where TException : Exception
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is TException found)
            {
                return found;
            }
        }

        return null;
    }
}