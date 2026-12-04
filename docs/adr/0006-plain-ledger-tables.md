# 0006: Ledger entries stay in plain tables

## Status

Accepted

## Context

Entries are append-only. Today that's enforced in code: the DbContext throws if a LedgerEntry or LedgerTransaction is modified or deleted. Raw SQL or a DBA can still update a row. Reconciliation only catches an edit that breaks `Balance == sum(entries)` or sum-to-zero. An edit that changes both entries of a transaction and both account balances to match passes it. SQL Server 2022 and Azure SQL have append-only ledger tables (`LEDGER = ON (APPEND_ONLY = ON)`), which block UPDATE and DELETE in the engine and keep a hash chain that can prove nobody tampered with the data. Both SQL Server 2025 in Testcontainers and Azure SQL support them, so support wasn't the question. Cost was.

## Decision

I kept plain tables. The costs:

- EF Core can't model a ledger table. The migration would be raw SQL, and an existing table can't be converted, so it has to create a new table, copy the rows and swap names.
- EF's model snapshot would no longer describe the real table, and ledger tables limit later schema changes. Every future migration that touches entries would need checking by hand.
- It can never be turned off again.
- Tamper evidence only means something if the database digests are stored outside the database, for example in immutable Azure Blob storage. I don't have that locally or in this project's budget.
- The reconciliation tests inject bad rows and delete them afterwards. With an append-only table they couldn't clean up.

## Consequences

- Append-only is enforced by the app, not by the engine. Someone with write access to the database can still change history. Reconciliation reports it only if the edit leaves a balance or a transaction out of line. A careful edit that changes both entries and both balances consistently goes unnoticed.
- That gap is what ledger tables plus digests stored outside the database would close. I'd revisit this if there's a compliance requirement for tamper evidence. The switch would be one migration plus digest storage.
