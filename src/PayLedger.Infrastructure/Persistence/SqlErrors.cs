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

    // EF Core wraps errors it considers transient, so the SqlException can be a few levels down.
    public static bool IsDeadlock(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: DeadlockVictim })
            {
                return true;
            }
        }

        return false;
    }
}