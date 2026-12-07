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

- Hot account, median of 3 runs: the 409 rate went from 49.1% to 40.6%, conflicts from 40,305 to 37,005 a minute, and transfers that went through from 6,924 to 7,733 a minute. p95 went up from 448 ms to 473 ms.
- It helped less than I expected. When a writer commits, every read waiting on it wakes up, reads the same new version, and they race again. `LCK_M_S` waits now sit next to `LCK_M_U`.
- Accounts nobody else is writing see no change, because the read has nothing to wait for.
- Two tests guard this. One holds an uncommitted write on the source account and checks that the transfer waits on the `SELECT`, with no open transaction and no exclusive lock, and then goes through with 0 conflicts. The other runs 50 transfers in both directions between two accounts and checks there's no deadlock and the ledger balances.
