# 0013: Locking read of the accounts in a transfer

## Status

Accepted. Amends 0003.

## Context

In the Step 9 load test, 50 users debiting one hot account got a 409 for 49% of their transfers. Each transfer that went through came with about 5.8 rowversion conflicts, and the wait stats showed why: 37,285 `LCK_M_U` waits for 39,922 conflicts. A transfer read the account from the READ_COMMITTED_SNAPSHOT version, which was the row another transfer was already replacing. Its `UPDATE` then waited for that commit and failed the rowversion check anyway. I looked at four ways to read the accounts:

- A snapshot read, as before. It never waits, but on a hot account most attempts are lost before they start.
- `UPDLOCK`. It lost for the reasons in 0003: every code path would have to lock in the same order, and the lock stays until the commit.
- A locking read (`READCOMMITTEDLOCK`). It waits for an uncommitted write to the same rows, reads what that write committed, and drops its shared locks as soon as the read is done.
- A single-statement update, `SET Balance = Balance - @amount WHERE ...`. It lost because the overdraft rule would move from Core into SQL, and the rowversion check would go.

## Decision

`TransferExecutor` loads both accounts with `SELECT * FROM [Accounts] WITH (READCOMMITTEDLOCK) WHERE [Id] IN (...)` through a parameterized `FromSql`. It runs before SaveChanges opens the transaction, so the session holds no lock while it waits. The rowversion check, the bounded retry, the single transaction and the idempotency claim stay as they were. Every other read stays on snapshot isolation.

## Consequences

- Hot account, median of 3 runs with min and max: the 409 rate went from 49.1% (48.0–49.2%) to 40.6% (40.6–42.3%), and conflicts per successful transfer from 5.77 (5.58–5.91) to 4.78 (4.77–5.13). Both moved outside the run-to-run range.
- Successful transfers rose from 115.4/s (113.7–120.7) to 128.9/s (120.3–130.2). That's 12% at the median, more than the 3.9% drift that history (which doesn't run this code) showed between the phases, but the ranges overlap, so it isn't a proven throughput gain. Total requests went from 227/s to 217/s.
- p95 got 25 ms worse, from 448 ms (443–457) to 473 ms (465–481), outside the range. That's the trade-off. p50 and p99 stayed within the range.
- I kept it because each 409 is a request the client has to send again, and fewer conflicts mean less wasted work in the API and SQL Server.
- A likely explanation for the small effect, not a proven one: the reads released by one commit read the same new version and race again. `LCK_M_S` waits went from 1,685 to 34,580 per run, about 4.8 per successful commit, the same as the conflicts per success.
- Spread, where no two transfers share an account, stayed within its range for p50, p95 and requests/s. Its p99 rose 0.7 to 1.5 ms above the before max, which can't be separated from that drift or from the cost of the extra shared lock every transfer now takes.
- Two tests guard this. One holds an uncommitted write on the source account and checks that the transfer waits on the `SELECT`, with no open transaction and no exclusive lock, and then goes through with 0 conflicts. The other runs 50 transfers in both directions between two accounts and checks there's no deadlock and the ledger balances.
