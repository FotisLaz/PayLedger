# The outbox claim let only one instance work at a time

## What happened

During the Step 6 review I made the two-dispatchers test assert that each dispatcher delivers at least one event. It failed 20 runs out of 20: one dispatcher expanded and delivered all 40 events, and the other reported no work at all. No event was expanded twice and no delivery was sent twice, so subscribers saw nothing wrong. But while one instance held a claim, a second instance claimed nothing, so scaling out added no throughput.

I reproduced it on a separate SQL Server with READ_COMMITTED_SNAPSHOT on. One session held a claim of 5 of 40 pending rows in an open transaction, and a second session ran the same claim 1 second later:

| Claim | Rows the second claim got |
|---|---|
| `ORDER BY NextAttemptAt`, as shipped | 0 |
| plus `READCOMMITTEDLOCK` | 0 |
| plus `INDEX(IX_OutboxMessages_Pending)` | 0 |
| no `ORDER BY` | 5 |

## Root cause

I captured the actual execution plans of both claims on a copy of the `AddOutbox` schema with 40 pending rows:

- With `ORDER BY`: Clustered Index Scan (actual rows 40), then Sort (5), Top (5), Clustered Index Update (5).
- Without it: Clustered Index Scan (actual rows 5), then Top (5), Clustered Index Update (5).

The message claim and the delivery claim had the same shapes. A Sort returns nothing until it has read all its input, so Top couldn't stop the scan, and the scan read every due row. The scan carries `UPDLOCK`, so each of those rows got a U lock.

`sys.dm_tran_locks` for the first session, after its claim statement finished and with its transaction still open, showed KEY U x35 and KEY X x15 with the `ORDER BY`, and only KEY X x15 without it. The 35 U locks sit on the rows the claim read but didn't take. UPDLOCK keeps them until the transaction ends, and the second claim's READPAST skipped every locked row, so it found nothing.

In the dispatcher, an expansion holds these locks for its whole transaction, and a delivery claim for the length of its statement. `RunOnceAsync` stops when a batch comes back short, so the second instance returned with nothing until its next tick. `READCOMMITTEDLOCK` changed nothing, so snapshot reads weren't the cause.

## Fix

Both claims dropped the `ORDER BY`. The scan now stops after the batch, and the first claim holds X locks on its own rows only. Rows come out in the order the scan returns them instead of by `NextAttemptAt`. The dispatcher drains every due row in each run, so the order inside a run doesn't matter.

## Prevention

- `Second_dispatcher_expands_other_messages_while_a_claim_is_held_open` pauses an expansion right after its claim, and `Second_dispatcher_claims_other_deliveries_while_a_claim_is_held_open` holds a delivery claim in an open transaction. Both assert that a second claim gets 5 other rows, and both failed with the `ORDER BY`.
- The two-dispatchers test now asserts that each dispatcher delivered at least one event. It passed 10 runs out of 10 after the fix.
- For a queue claim with `UPDLOCK, READPAST`, I check the locks the first claim still holds, not only how many rows it got.
- The outbox has no cleanup yet, so the tables grow. Correction: the clustered index scans in the plans above weren't a cost choice for a small table. Both claims scanned at 200,000 rows too, because the filtered indexes lacked a column the claims read. See the postmortem `2026-12-05-filtered-index-not-used.md`.