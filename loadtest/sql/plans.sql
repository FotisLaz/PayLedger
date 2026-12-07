-- Diagnostic runs only, with LAST_QUERY_PLAN_STATS = ON. For the top statements by total elapsed time, prints the
-- operators of the last actual plan (estimated and actual rows), then each plan's XML. The last actual plan has no
-- I/O counters; logical reads come from Query Store in diag-collect.sql.
SET NOCOUNT ON;

DROP TABLE IF EXISTS #top;
SELECT TOP (8)
    ROW_NUMBER() OVER (ORDER BY qs.total_elapsed_time DESC) AS rank_by_time,
    qs.plan_handle, qs.execution_count, qs.total_elapsed_time / 1000 AS total_ms,
    LEFT(REPLACE(REPLACE(SUBSTRING(st.text, qs.statement_start_offset / 2 + 1, 4000), CHAR(13), ' '), CHAR(10), ' '), 140) AS statement_text
INTO #top
FROM sys.dm_exec_query_stats qs
CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) st
WHERE st.text NOT LIKE N'%sys.%'
  AND (st.text LIKE N'%LedgerEntries%' OR st.text LIKE N'%IdempotencyRecords%'
    OR st.text LIKE N'%OutboxMessages%' OR st.text LIKE N'%Accounts%')
ORDER BY qs.total_elapsed_time DESC;

PRINT '== Top statements';
SELECT rank_by_time, execution_count, total_ms, statement_text FROM #top ORDER BY rank_by_time;

PRINT '== Operators of each last actual plan';
WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan')
SELECT t.rank_by_time,
       op.value('@NodeId', 'int') AS node,
       op.value('@PhysicalOp', 'varchar(40)') AS physical_op,
       LEFT(ISNULL(op.value('(*/Object/@Index)[1]', 'nvarchar(128)'), ''), 45) AS index_name,
       op.value('@EstimateRows', 'float') AS est_rows,
       op.value('sum(RunTimeInformation/RunTimeCountersPerThread/@ActualRows)', 'float') AS actual_rows
FROM #top t
CROSS APPLY sys.dm_exec_query_plan_stats(t.plan_handle) ps
CROSS APPLY ps.query_plan.nodes('//RelOp') n(op)
ORDER BY t.rank_by_time, node;

PRINT '== Plan XML';
SELECT t.rank_by_time, CAST(ps.query_plan AS nvarchar(max)) AS plan_xml
FROM #top t
CROSS APPLY sys.dm_exec_query_plan_stats(t.plan_handle) ps
ORDER BY t.rank_by_time;
