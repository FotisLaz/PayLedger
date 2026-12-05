using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace PayLedger.Infrastructure.Persistence;

public static class SqlErrors
{
    private const int UniqueConstraintViolation = 2627;
    private const int UniqueIndexViolation = 2601;
    private const int DeadlockVictim = 1205;

    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: UniqueConstraintViolation or UniqueIndexViolation };

    public static bool IsDeadlock(Exception exception) => FindSqlException(exception) is { Number: DeadlockVictim };

    // SQL Server's message text can carry row values, such as the key of a duplicate row, so a log describes a SQL
    // failure by its error number instead of attaching the exception. Null when the failure didn't come from SQL Server.
    public static int? ErrorNumber(Exception exception) => FindSqlException(exception)?.Number;

    // EF Core wraps errors it considers transient, so the SqlException can be a few levels down.
    private static SqlException? FindSqlException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql)
            {
                return sql;
            }
        }

        return null;
    }
}