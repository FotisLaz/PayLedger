# The outbox claims and pending count scanned the whole table

## What happened

Step 6 gave both outbox claims a filtered index on `NextAttemptAt` for pending rows. Its plan test saw a clustered index scan, and I dropped the test, thinking the optimizer picks a scan on a one-row table. During Step 7 I measured on 200,000 processed rows. The scan was still there: 18,390 logical reads for the message claim and 3,147 for the delivery claim. The `outbox_pending` message count read about 19,400. The dispatcher runs both claims every second in every instance, even with nothing to do, and the monitor runs the count every 15 seconds, so each tick read the whole outbox history.

The Step 7 scratch database was gone, so I rebuilt it in the `plsmoke` compose project. I applied the migrations with `dotnet ef database update`, then ran 200 cycles of 1,000 events: insert unprocessed messages, run the app's exact message claim, expand them into Pending deliveries and mark them processed in one transaction, run the exact delivery claim, mark the deliveries Delivered, then run the count and both claims again with nothing due. The app's own queries created and updated the automatic statistics along the way. It ended at 200,000 processed messages and deliveries, with 10 pending of each. The clustered indexes came to 22,429 and 3,980 pages, a bit bigger than in Step 7, and the scans showed the same pattern.

## Root cause

The actual plans, run through `sp_executesql` with the app's parameters:

| Query | Plan | Logical reads |
|---|---|---|
| Message claim | Clustered Index Scan, Top, Clustered Index Update | 22,489 |
| Delivery claim | Clustered Index Scan, Top, Clustered Index Update | 4,040 |
| Count, messages half | Clustered Index Scan (parallel), cost 16.4 | 23,683 |
| Count, deliveries half | Index Scan of `IX_WebhookDeliveries_Pending` | 6 |

The types matched: `@now` was `datetimeoffset(7)` like the column, and `'Pending'` was a varchar literal against a `varchar(16)` column. The only `CONVERT_IMPLICIT` was TOP's int to bigint. The statistics were stale: the `Status` histogram said 903 Pending and both filtered indexes' statistics said 1,000 rows, all sampled at a busy moment, when there were 10. Under the TOP's row goal that made the scan look cheap: 20 rows estimated, 1,144 without the row goal, 3,480 rows to read. It actually read all 200,000.

But the stale statistics weren't the cause. I changed one thing at a time on the delivery claim, each in a transaction that I rolled back:

| Change | Plan | Reads | Cost |
|---|---|---|---|
| None, fresh compile | Clustered scan | 4,040 | 0.06 |
| Row goal disabled | Clustered scan | 4,040 | 0.08 |
| Statistics updated with FULLSCAN (estimate 10, no row goal) | Clustered scan | 4,040 | 3.36 |
| `INCLUDE (Status)` | Clustered scan | 4,020 | 3.36 |
| `INCLUDE (Status)`, index forced, to compare costs only | Seek, estimated 200,000 rows, key lookup per row | 108 | 45.1 |
| `INCLUDE (Attempts)` | Seek of the filtered index | 73 | 0.28 |

The message claim behaved the same way: the scan stayed with FULLSCAN statistics (cost 16.9), the forced index cost 10.7, and `INCLUDE (ProcessedAt)` gave a seek with 73 reads.

In the forced plans, the seek of the filtered index was estimated at 200,000 rows, every row in the table, although the index held 10. I didn't find why the estimate ignores the filter. With a key lookup per estimated row, any plan through the index cost far more than the clustered scan. A plan with no lookups costs 0.28 at the same estimate, so the index only wins when it holds every column the statement reads:

- The message claim and count need `ProcessedAt`. SQL Server keeps the `IS NULL` filter as a residual predicate and checks it on every row. The forced plan's lookup did nothing but check `ProcessedAt IS NULL`.
- The delivery claim needs `Attempts`, because it sets `Attempts = Attempts + 1`. An equality filter like `Status = 'Pending'` isn't checked again, so `Status` was never missing. That's why the delivery count already used its index and why `INCLUDE (Status)` changed nothing in Step 7.

## Fix

A new migration, `CoverOutboxPendingIndexes`, adds `INCLUDE (ProcessedAt)` to `IX_OutboxMessages_Pending` and `INCLUDE (Attempts)` to `IX_WebhookDeliveries_Pending`. On the rebuilt database:

| Query | Before | After | After 20 more cycles, statistics stale again |
|---|---|---|---|
| Message claim | 22,489 | 73 | 198 |
| Delivery claim | 4,040 | 73 | 187 |
| Count, messages half | 23,683 | 2 | 130 |
| Count, deliveries half | 6 | 2 | 119 |

All of these plans read only the filtered indexes. The numbers after more cycles grow with the filtered indexes themselves, which held 131 and 120 pages for 20 rows, because churn leaves emptied pages behind until cleanup frees them. The clustered indexes had 24,673 and 4,322 pages by then.

EF's migration drops and recreates the indexes, which locks the table while each one builds. That took 380 ms here. On a large real table I'd create the new index with `ONLINE = ON` (Azure SQL or Enterprise edition) or run it in a quiet window. I left the migration as EF wrote it.

## Prevention

- `OutboxQueryPlanTests` seeds 100,000 finished messages and deliveries in a database of its own and checks SQL Server's logical reads for the exact claim and count statements, with a limit of 300. Before the fix they read 12,700, 1,795 and 13,322 pages and all three failed. After it they read 187, 194 and 4.
- The index configurations say that every column a claim reads has to be in its index. A new column in a claim fails these tests if it's missing from the index.
- A plan test on a near-empty table proves nothing. I check plans at a size where a scan costs real reads, and I assert on reads instead of plan shape.
