# Duplicate webhook deliveries deadlocked

## What happened

While writing Step 5, `Parallel_deliveries_of_the_same_event_credit_once` failed in one full test run. One of 10 parallel deliveries of the same `charge.succeeded` event got a 500. The log showed SQL error 1205 (deadlock victim) after two webhook batches had each waited about 4.5 seconds before SQL Server's deadlock monitor, which checks every 5 seconds by default, picked a victim. No money moved twice: the victim rolled back, and the other delivery credited the deposit once. A real provider would have retried the 500. A stress run of 150 rounds of 10 parallel duplicates hit the deadlock 14 times.

## Root cause

The webhook wrote everything in one SaveChanges, and EF Core sends it as one batch: `UPDATE Accounts` (rowversion check), `INSERT LedgerTransactions`, `INSERT ProcessedWebhookEvents`, `UPDATE Deposits`, `INSERT LedgerEntries`. A rowversion miss doesn't stop the batch on the server. EF only throws after reading the row counts. The deadlock graphs all showed the same cycle:

- Delivery A read fresh rowversions. Its `UPDATE Accounts` succeeded, so it held an X lock on the settlement account's `PK_Accounts` row. It then waited for the X lock on the event's `PK_ProcessedWebhookEvents` key.
- Delivery B read stale rowversions. Its `UPDATE Accounts` matched 0 rows and kept no lock. It inserted the event key (X), and then the foreign key check of `INSERT LedgerEntries` needed an S lock on that same account row.

A doomed duplicate held the event key and waited on the accounts, while a live one held the accounts and waited on the event key.

## Fix

The event id is now the first write. Each attempt opens an explicit transaction, inserts the `ProcessedWebhookEvent` and saves it, then reads the deposit and applies the state change, the entries and the balances, then commits. A concurrent duplicate waits on the event key and gets a unique violation once the first delivery commits, so it never touches the deposit or the accounts. It returns 200. Everything still commits together. `OptimisticRetry` also treats error 1205 as a conflict and retries, as a safety net. The same stress run had 0 deadlocks after the fix.

## Prevention

- The parallel duplicates test now runs 5 rounds with jittered arrivals and asserts that `OptimisticRetry` logged nothing, so a duplicate that reaches the accounts fails the test even when the deadlock retry would have hidden it. Against the old code it failed on its first run.
- When a write has a unique key that decides whether the rest should happen at all, I write that key first, in its own statement inside the transaction.
- A rowversion miss in an EF batch doesn't stop the remaining statements. I keep that in mind when reading lock orders.
