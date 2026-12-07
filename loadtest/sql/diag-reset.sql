-- Runs right after the warm-up: wait and latch stats and Query Store start from zero for the measured window.
-- Index operational stats can't be cleared, so a snapshot is kept in tempdb and diag-collect.sql reports the difference.
SET NOCOUNT ON;

DBCC SQLPERF('sys.dm_os_wait_stats', CLEAR) WITH NO_INFOMSGS;
DBCC SQLPERF('sys.dm_os_latch_stats', CLEAR) WITH NO_INFOMSGS;
ALTER DATABASE PayLedgerLoad SET QUERY_STORE CLEAR;

DROP TABLE IF EXISTS tempdb.dbo.LoadIndexStatsBaseline;
SELECT object_id, index_id,
       SUM(leaf_insert_count) AS leaf_insert_count,
       SUM(leaf_update_count) AS leaf_update_count,
       SUM(leaf_allocation_count) AS leaf_allocation_count,
       SUM(row_lock_wait_count) AS row_lock_wait_count,
       SUM(row_lock_wait_in_ms) AS row_lock_wait_in_ms,
       SUM(page_lock_wait_count) AS page_lock_wait_count,
       SUM(page_latch_wait_count) AS page_latch_wait_count,
       SUM(page_latch_wait_in_ms) AS page_latch_wait_in_ms,
       SUM(page_io_latch_wait_count) AS page_io_latch_wait_count,
       SUM(page_io_latch_wait_in_ms) AS page_io_latch_wait_in_ms
INTO tempdb.dbo.LoadIndexStatsBaseline
FROM sys.dm_db_index_operational_stats(DB_ID(N'PayLedgerLoad'), NULL, NULL, NULL)
GROUP BY object_id, index_id;

SELECT CONCAT('reset at ', CONVERT(varchar(33), SYSUTCDATETIME(), 126), 'Z') AS diag_reset;
