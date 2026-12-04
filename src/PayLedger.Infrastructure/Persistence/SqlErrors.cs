using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace PayLedger.Infrastructure.Persistence;

public static class SqlErrors
{
    private const int UniqueConstraintViolation = 2627;
    private const int UniqueIndexViolation = 2601;

    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: UniqueConstraintViolation or UniqueIndexViolation };
}