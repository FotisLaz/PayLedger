namespace PayLedger.Infrastructure.Paging;

public sealed record KeysetPage<T>(IReadOnlyList<T> Items, KeysetCursor? Next)
{
    // Queries fetch one row more than the limit; that extra row tells us whether there is a next page without a COUNT query.
    public static KeysetPage<T> FromRows(List<T> rows, int limit, Func<T, KeysetCursor> cursorOf)
    {
        if (rows.Count <= limit)
        {
            return new KeysetPage<T>(rows, null);
        }

        rows.RemoveAt(limit);
        return new KeysetPage<T>(rows, cursorOf(rows[^1]));
    }
}