-- Reads every index of the tables a run touches, so each run starts with the same pages in the buffer pool
-- instead of paying for reads from disk that depend on what the warm-up happened to touch. Filtered indexes are
-- skipped: an index hint on them fails, and they only hold the small outbox backlog.
SET NOCOUNT ON;

DECLARE @sql nvarchar(max) = N'';
SELECT @sql += CONCAT(N'SELECT COUNT_BIG(*) FROM ', QUOTENAME(s.name), N'.', QUOTENAME(t.name),
                      N' WITH (INDEX(', QUOTENAME(i.name), N'));', CHAR(10))
FROM sys.indexes i
JOIN sys.tables t ON t.object_id = i.object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE i.type IN (1, 2) AND i.has_filter = 0 AND t.is_ms_shipped = 0 AND t.name <> N'__EFMigrationsHistory';

EXEC sys.sp_executesql @sql;
