# 0005: Reconciliation reads in one SNAPSHOT transaction

## Status

Accepted

## Context

Reconciliation checks that every account's `Balance` equals the sum of its entries, and that every transaction has at least two entries summing to zero. It runs while transfers are committing. If it reads a balance before a transfer commits and the entries after, it reports a mismatch that isn't real. The report is six queries: two counts, a mismatch count and list for accounts, and the same for transactions. I looked at three options: plain READ COMMITTED with RCSI, one big statement under RCSI, and one SNAPSHOT transaction around all six queries.

## Decision

The reconciler opens a SNAPSHOT transaction and runs all six queries in it. SNAPSHOT pins every read to the committed state at the first query, takes no shared locks, and never waits for a writer. A transfer that's in flight, or commits halfway through, is either fully in the report or fully out of it. A migration turns on `ALLOW_SNAPSHOT_ISOLATION` with a guard, like the RCSI one. Azure SQL already has it on.

Plain RCSI lost because it's consistent per statement, not across statements. Each check is a single statement, so it can't report a false mismatch on its own, but the counts and lists can describe different moments. A test proves it: with READ COMMITTED, a transfer committed between the first and second query shows up in `TransactionsChecked`. One big UNION ALL statement under RCSI would work, but it squashes counts and two lists of different shapes into one row type. ADR 0003 rejected SNAPSHOT for transfers because of update conflicts (error 3960). A read-only transaction can't hit that.

## Consequences

- No false mismatches while transfers run. Tested with a held uncommitted transfer, a transfer committed between queries, and 20 parallel transfers.
- The version store already exists because of RCSI. A long reconciliation keeps old versions around for its whole run, so Step 9 should time it on a big ledger.
- Correctness no longer depends on the database-wide RCSI setting.
- The lists stop at 100 rows each. The counts are always complete.
