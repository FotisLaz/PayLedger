-- Runs right after the measured window, in the PayLedgerLoad database.
SET NOCOUNT ON;

-- PREEMPTIVE_OS_FLUSHFILEBUFFERS stays in: on SQL Server for Linux it's the fsync of every log flush, so it's real
-- commit latency, not background noise.
PRINT '== Top waits in the measured window (benign waits left out)';
WITH w AS (
    SELECT wait_type, waiting_tasks_count, wait_time_ms, signal_wait_time_ms
    FROM sys.dm_os_wait_stats
    WHERE wait_time_ms > 0
      AND wait_type NOT IN (
        N'BROKER_EVENTHANDLER', N'BROKER_RECEIVE_WAITFOR', N'BROKER_TASK_STOP', N'BROKER_TO_FLUSH', N'BROKER_TRANSMITTER',
        N'CHECKPOINT_QUEUE', N'CHKPT', N'CLR_AUTO_EVENT', N'CLR_MANUAL_EVENT', N'CLR_SEMAPHORE', N'DIRTY_PAGE_POLL',
        N'DISPATCHER_QUEUE_SEMAPHORE', N'FT_IFTS_SCHEDULER_IDLE_WAIT', N'FT_IFTSHC_MUTEX', N'HADR_FILESTREAM_IOMGR_IOCOMPLETION',
        N'HADR_WORK_QUEUE', N'KSOURCE_WAKEUP', N'LAZYWRITER_SLEEP', N'LOGMGR_QUEUE', N'MEMORY_ALLOCATION_EXT',
        N'ONDEMAND_TASK_QUEUE', N'PARALLEL_REDO_DRAIN_WORKER', N'PARALLEL_REDO_LOG_CACHE', N'PARALLEL_REDO_TRAN_LIST',
        N'PARALLEL_REDO_WORKER_SYNC', N'PARALLEL_REDO_WORKER_WAIT_WORK',
        N'PREEMPTIVE_XE_GETTARGETSTATE', N'PVS_PREALLOCATE', N'PWAIT_ALL_COMPONENTS_INITIALIZED', N'PWAIT_DIRECTLOGCONSUMER_GETNEXT',
        N'PWAIT_EXTENSIBILITY_CLEANUP_TASK', N'QDS_ASYNC_QUEUE', N'QDS_CLEANUP_STALE_QUERIES_TASK_MAIN_LOOP_SLEEP',
        N'QDS_PERSIST_TASK_MAIN_LOOP_SLEEP', N'QDS_SHUTDOWN_QUEUE', N'REDO_THREAD_PENDING_WORK', N'REQUEST_FOR_DEADLOCK_SEARCH',
        N'RESOURCE_QUEUE', N'SERVER_IDLE_CHECK', N'SLEEP_BPOOL_FLUSH', N'SLEEP_DBSTARTUP', N'SLEEP_DCOMSTARTUP',
        N'SLEEP_MASTERDBREADY', N'SLEEP_MASTERMDREADY', N'SLEEP_MASTERUPGRADED', N'SLEEP_MSDBSTARTUP', N'SLEEP_SYSTEMTASK',
        N'SLEEP_TASK', N'SLEEP_TEMPDBSTARTUP', N'SNI_HTTP_ACCEPT', N'SOS_WORK_DISPATCHER', N'SP_SERVER_DIAGNOSTICS_SLEEP',
        N'SQLTRACE_BUFFER_FLUSH', N'SQLTRACE_INCREMENTAL_FLUSH_SLEEP', N'SQLTRACE_WAIT_ENTRIES', N'UCS_SESSION_REGISTRATION',
        N'VDI_CLIENT_OTHER', N'WAIT_FOR_RESULTS', N'WAITFOR', N'WAITFOR_TASKSHUTDOWN', N'WAIT_XTP_RECOVERY',
        N'WAIT_XTP_HOST_WAIT', N'WAIT_XTP_OFFLINE_CKPT_NEW_LOG', N'WAIT_XTP_CKPT_CLOSE', N'XE_DISPATCHER_JOIN',
        N'XE_DISPATCHER_WAIT', N'XE_LIVE_TARGET_TVF', N'XE_TIMER_EVENT', N'SOS_SCHEDULER_YIELD_IDLE')
      AND wait_type NOT LIKE N'HADR_%')
SELECT TOP (15) wait_type, waiting_tasks_count AS tasks, wait_time_ms, signal_wait_time_ms AS signal_ms,
       CAST(100.0 * wait_time_ms / SUM(wait_time_ms) OVER () AS decimal(5, 1)) AS pct,
       CAST(1.0 * wait_time_ms / NULLIF(waiting_tasks_count, 0) AS decimal(10, 2)) AS avg_ms
FROM w ORDER BY wait_time_ms DESC;

PRINT '== Top latch classes';
SELECT TOP (5) latch_class, waiting_requests_count AS requests, wait_time_ms
FROM sys.dm_os_latch_stats WHERE wait_time_ms > 0 ORDER BY wait_time_ms DESC;

PRINT '== Index operational stats, measured window only (difference from the snapshot after the warm-up)';
WITH now_stats AS (
    SELECT object_id, index_id,
           SUM(leaf_insert_count) AS leaf_insert_count, SUM(leaf_update_count) AS leaf_update_count,
           SUM(leaf_allocation_count) AS leaf_allocation_count,
           SUM(row_lock_wait_count) AS row_lock_wait_count, SUM(row_lock_wait_in_ms) AS row_lock_wait_in_ms,
           SUM(page_lock_wait_count) AS page_lock_wait_count,
           SUM(page_latch_wait_count) AS page_latch_wait_count, SUM(page_latch_wait_in_ms) AS page_latch_wait_in_ms,
           SUM(page_io_latch_wait_count) AS page_io_latch_wait_count, SUM(page_io_latch_wait_in_ms) AS page_io_latch_wait_in_ms
    FROM sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL)
    GROUP BY object_id, index_id)
SELECT LEFT(OBJECT_NAME(n.object_id), 24) AS table_name, LEFT(i.name, 40) AS index_name,
       n.leaf_insert_count - ISNULL(b.leaf_insert_count, 0) AS inserts,
       n.leaf_update_count - ISNULL(b.leaf_update_count, 0) AS updates,
       n.leaf_allocation_count - ISNULL(b.leaf_allocation_count, 0) AS leaf_allocations,
       n.page_latch_wait_count - ISNULL(b.page_latch_wait_count, 0) AS page_latch_waits,
       n.page_latch_wait_in_ms - ISNULL(b.page_latch_wait_in_ms, 0) AS page_latch_ms,
       n.row_lock_wait_count - ISNULL(b.row_lock_wait_count, 0) AS row_lock_waits,
       n.row_lock_wait_in_ms - ISNULL(b.row_lock_wait_in_ms, 0) AS row_lock_ms,
       n.page_io_latch_wait_count - ISNULL(b.page_io_latch_wait_count, 0) AS page_io_waits
FROM now_stats n
JOIN sys.indexes i ON i.object_id = n.object_id AND i.index_id = n.index_id
LEFT JOIN tempdb.dbo.LoadIndexStatsBaseline b ON b.object_id = n.object_id AND b.index_id = n.index_id
WHERE OBJECTPROPERTY(n.object_id, 'IsMsShipped') = 0
  AND (n.leaf_insert_count - ISNULL(b.leaf_insert_count, 0) > 0
       OR n.leaf_update_count - ISNULL(b.leaf_update_count, 0) > 0
       OR n.page_latch_wait_count - ISNULL(b.page_latch_wait_count, 0) > 0
       OR n.row_lock_wait_count - ISNULL(b.row_lock_wait_count, 0) > 0)
ORDER BY page_latch_ms DESC, inserts DESC;

PRINT '== Query Store: top statements by total duration in the measured window';
SELECT TOP (15)
    q.query_id,
    SUM(rs.count_executions) AS executions,
    CAST(SUM(rs.avg_duration * rs.count_executions) / 1000.0 AS decimal(12, 0)) AS total_ms,
    CAST(SUM(rs.avg_duration * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS decimal(10, 3)) AS avg_ms,
    CAST(SUM(rs.avg_cpu_time * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS decimal(10, 3)) AS avg_cpu_ms,
    CAST(SUM(rs.avg_logical_io_reads * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS decimal(12, 1)) AS avg_logical_reads,
    CAST(SUM(rs.avg_physical_io_reads * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS decimal(12, 2)) AS avg_physical_reads,
    CAST(SUM(rs.avg_log_bytes_used * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS decimal(12, 0)) AS avg_log_bytes,
    LEFT(REPLACE(REPLACE(qt.query_sql_text, CHAR(13), ' '), CHAR(10), ' '), 160) AS query_text
FROM sys.query_store_runtime_stats rs
JOIN sys.query_store_plan p ON p.plan_id = rs.plan_id
JOIN sys.query_store_query q ON q.query_id = p.query_id
JOIN sys.query_store_query_text qt ON qt.query_text_id = q.query_text_id
GROUP BY q.query_id, qt.query_sql_text
ORDER BY total_ms DESC;

PRINT '== Query Store: waits per statement (top 15)';
SELECT TOP (15) p.query_id, ws.wait_category_desc, SUM(ws.total_query_wait_time_ms) AS wait_ms
FROM sys.query_store_wait_stats ws
JOIN sys.query_store_plan p ON p.plan_id = ws.plan_id
GROUP BY p.query_id, ws.wait_category_desc
ORDER BY wait_ms DESC;

PRINT '== Memory and size';
SELECT
    (SELECT CAST(value_in_use AS bigint) FROM sys.configurations WHERE name = N'max server memory (MB)') AS max_server_memory_mb,
    (SELECT committed_target_kb / 1024 FROM sys.dm_os_sys_info) AS committed_target_mb,
    (SELECT physical_memory_in_use_kb / 1024 FROM sys.dm_os_process_memory) AS memory_in_use_mb,
    (SELECT total_physical_memory_kb / 1024 FROM sys.dm_os_sys_memory) AS container_memory_mb,
    (SELECT SUM(CASE WHEN type = 0 THEN size END) * 8 / 1024 FROM sys.database_files) AS data_file_mb,
    (SELECT SUM(CASE WHEN type = 1 THEN size END) * 8 / 1024 FROM sys.database_files) AS log_file_mb,
    (SELECT SUM(used_page_count) * 8 / 1024 FROM sys.dm_db_partition_stats) AS used_data_mb,
    (SELECT COUNT_BIG(*) * 8 / 1024 FROM sys.dm_os_buffer_descriptors WHERE database_id = DB_ID()) AS buffer_pool_mb_for_db;

PRINT '== Row counts after the run';
SELECT
    (SELECT COUNT_BIG(*) FROM dbo.LedgerEntries) AS ledger_entries,
    (SELECT COUNT_BIG(*) FROM dbo.LedgerTransactions) AS ledger_transactions,
    (SELECT COUNT_BIG(*) FROM dbo.IdempotencyRecords) AS idempotency_records,
    (SELECT COUNT_BIG(*) FROM dbo.OutboxMessages) AS outbox_messages,
    (SELECT COUNT_BIG(*) FROM dbo.OutboxMessages WHERE ProcessedAt IS NULL) AS outbox_unprocessed;
