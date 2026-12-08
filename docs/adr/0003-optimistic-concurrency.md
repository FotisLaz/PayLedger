# 0003: Optimistic concurrency with bounded retry

## Status

Accepted. Amended by 0013.

## Context

Two transfers that debit the same account at the same time must not both read a balance of 100.00 and both spend it. I looked at four options: optimistic concurrency with a `rowversion` on Account, pessimistic locks (`UPDLOCK` when reading the accounts), SERIALIZABLE transactions, and a single-writer queue per account. I also had to pick the isolation level for reads.

## Decision

A transfer reads both accounts without locks, posts the entries in memory and saves with `UPDATE ... WHERE Id = @id AND RowVersion = @old`. If another transfer got there first, EF Core throws `DbUpdateConcurrencyException`. I clear the change tracker, wait a random 10 to 50 ms times the attempt number, reload and try again. After 5 attempts the API returns 409 with `Retry-After: 1`, and the client retries with the same Idempotency-Key.

`UPDLOCK` lost because two transfers going A to B and B to A can deadlock unless every code path locks in the same order, and it blocks readers of those rows. SERIALIZABLE adds range locks and more deadlocks under load. A single-writer queue gives the best throughput on a hot account, but it turns every transfer into async work, which is too much for this step.

I also turned on READ_COMMITTED_SNAPSHOT with a migration. Reads see the last committed version instead of waiting for writers, so account reads, history and reconciliation never block a transfer. Stale reads are safe here because nothing relies on read locks. A stale balance fails the rowversion check and is retried, and the `Balance >= -OverdraftLimit` check constraint is the backstop. Azure SQL Database has it on by default, so tests now match production. The cost is a 14-byte version tag on updated rows and a version store in tempdb, or in the database when Accelerated Database Recovery is on. SNAPSHOT isolation lost because its update conflict error (3960) would be a second conflict path next to the rowversion.

## Consequences

- With 50 parallel transfers of 10.00 from 100.00, exactly 10 succeed. A typical run retries about 14 conflicts on the server and none run out of attempts.
- A hot account caps throughput, because colliding writers retry instead of queueing. Step 9 will measure it.
- Clients have to treat 409 as "retry with the same key".
- The migration's Down leaves RCSI on. Rolling back a schema change shouldn't change how every query is isolated.
