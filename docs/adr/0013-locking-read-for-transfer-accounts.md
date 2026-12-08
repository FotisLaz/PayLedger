# 0013: Locking read of the accounts in a transfer

## Status

Accepted. Amends 0003.

## Context

In the Step 9 load test, 50 users debiting one account got a 409 for 49% of their transfers. A transfer read the account from the snapshot, which was the version another transfer was replacing, so its `UPDATE` waited for that commit and failed the rowversion check. I considered four ways to read the accounts: a snapshot read as before (never waits, but most attempts on a hot account fail), `UPDLOCK` (holds the lock until the commit, which makes the concurrency pessimistic, and needs every code path to lock in the same order or deadlock), a locking read with `READCOMMITTEDLOCK` (waits for an uncommitted write, then reads what it committed), and a single-statement balance update (moves the overdraft rule from Core into SQL and drops the rowversion check).

## Decision

`TransferExecutor` loads both accounts with a parameterized `FromSql` that uses `WITH (READCOMMITTEDLOCK)`. It runs before SaveChanges opens the transaction, so nothing is held while it waits. The rowversion check, retry, single transaction and idempotency stay as they were. Every other read stays on snapshot isolation.

## Consequences

- Hot account, median (min to max) of 3 runs: the 409 rate went from 49.1% (48.0–49.2%) to 40.6% (40.6–42.3%), and conflicts per successful transfer from 5.77 (5.58–5.91) to 4.78 (4.77–5.13). Both are outside the run-to-run range.
- Successful transfers went from 115.4/s (113.7–120.7) to 128.9/s (120.3–130.2). The ranges overlap and part of the gain may be phase drift, so it isn't a proven throughput gain.
- The trade-off: p95 on the hot account went from 448 to 473 ms, outside the range. Spread also looks slightly slower, against the direction of the drift, so the read may cost a little where nothing contends. That isn't proven.
- I kept it because each 409 is a request the client has to send again, and fewer conflicts mean less wasted work. `docs/performance.md` has the full numbers and evidence.
