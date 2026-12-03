# Failure modes

What the system does when a dependency or a client misbehaves, and the test that shows it. The database failures are simulated with EF Core interceptors that throw where a dropped connection would.

## Concurrency conflict on a transfer

**What fails:** two transfers touch the same account at once, and the second save finds a different `rowversion`.

**What the system does:** the whole save rolls back. The API reloads the accounts and tries again, up to 5 attempts with 10 to 50 ms of jittered backoff per attempt. If all 5 conflict, it releases the idempotency claim and returns 409 with `Retry-After: 1`, so the client can retry with the same key.

**Test:** `TransfersApiTests.Fifty_parallel_transfers_of_10_00_from_100_00_let_exactly_10_succeed`.

## Duplicate request

**What fails:** a client sends the same transfer twice, because of a timeout, a double click or a retry loop.

**What the system does:**
- Same key and body after the first one finished: it returns the stored response byte for byte with `Idempotent-Replayed: true`. No money moves.
- Same key while the first is still running: 409 with `Retry-After: 1`.
- Same key with a different body: 422 `idempotency-key-reuse`. The first transfer is untouched.

**Tests:** `IdempotencyTests.Replaying_a_key_with_the_same_body_returns_the_same_response`, `Same_body_with_different_formatting_is_a_replay`, `Key_still_in_progress_returns_409`, `Parallel_requests_with_the_same_key_move_money_once`, `Reusing_a_key_with_a_different_body_returns_422`.

## Database goes down in the middle of a transfer

**What fails:** SQL Server stops answering while a transfer is being saved.

**What the system does:**
- Before the commit: SQL Server rolls back the transaction, so no entry or balance changes. The API releases the claim and returns 500 ProblemDetails. A retry with the same key runs the transfer once.
- After the commit, but before the API hears back: the client gets a 500, but the entries, the balances and the completed idempotency record were committed together. A retry with the same key replays the 201 and nothing moves twice.
- Down long enough that the claim can't be released either: the key answers 409 until its 30 second lease runs out. After that a retry takes the claim over and runs the transfer once.

**Tests:** `TransferFailureTests.Transfer_is_rolled_back_when_the_database_fails_before_commit`, `Transfer_committed_before_the_connection_dropped_is_replayed_on_retry`, `Key_stays_in_progress_until_the_lease_expires_when_the_database_is_down`.

## Reconciliation runs while transfers are in flight

**What fails:** nothing is broken, but reconciliation reads balances and entries while transfers are committing. A naive read could see a balance before a transfer and its entries after it, and report a mismatch that isn't real.

**What the system does:** every reconciliation query runs in one SNAPSHOT transaction, so the whole report reflects one committed state. An uncommitted transfer is left out, and reconciliation doesn't wait for it. A transfer that commits halfway through the run is left out of every query, not just the later ones. See ADR 0005.

**Tests:** `ReconciliationTests.Reconciliation_does_not_wait_for_or_report_an_uncommitted_transfer`, `Reconciliation_sees_one_snapshot_when_a_transfer_commits_between_its_queries`, `Reconciliation_during_parallel_transfers_never_reports_a_mismatch`.

## Database is down when the reconciliation job runs

**What fails:** SQL Server stops answering during a scheduled reconciliation run.

**What the system does:** the job logs the error and waits for the next tick, 15 minutes by default. The API keeps running, because an unhandled exception in a background service would stop the host. On shutdown the job stops quietly and doesn't log the cancellation as an error.

**Tests:** `ReconciliationTests.Reconciliation_job_survives_a_database_failure_and_runs_again_next_time`, `Reconciliation_run_cancelled_by_shutdown_is_not_logged_as_an_error`, `ReconciliationJobTests.Job_stops_quietly_when_the_host_shuts_down`.
