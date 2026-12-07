-- Runs once per phase, just before the base backup, so every restored run starts with the same Query Store settings.
SET NOCOUNT ON;

ALTER DATABASE PayLedgerLoad SET QUERY_STORE = ON;
ALTER DATABASE PayLedgerLoad SET QUERY_STORE (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL, WAIT_STATS_CAPTURE_MODE = ON);
ALTER DATABASE PayLedgerLoad SET QUERY_STORE CLEAR;
ALTER DATABASE SCOPED CONFIGURATION SET LAST_QUERY_PLAN_STATS = OFF;

SELECT d.recovery_model_desc, d.is_read_committed_snapshot_on, d.snapshot_isolation_state_desc,
       q.actual_state_desc AS query_store, q.query_capture_mode_desc, q.wait_stats_capture_mode_desc
FROM sys.databases d CROSS JOIN sys.database_query_store_options q
WHERE d.name = DB_NAME();
