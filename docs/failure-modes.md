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

## Provider is slow

**What fails:** `POST /charges` takes longer than the attempt timeout (3 seconds, 15 seconds in total).

**What the system does:**
- The standard resilience handler cancels the attempt and retries up to 3 times with exponential backoff and jitter. Every attempt sends the deposit id as the provider's Idempotency-Key, so if the slow attempt did create a charge, the retry gets that same charge back.
- If every attempt times out, the deposit stays Pending with no charge id. The API releases the idempotency claim and returns 503 `provider-unavailable` with `Retry-After: 5`.
- A retry with the same Idempotency-Key finds the same deposit and calls the provider again with the same key. If a charge was created after all, its webhook still resolves the deposit, because webhooks match on our deposit id and not on the charge id.
- Startup fails unless the provider's total timeout is shorter than the 30 second idempotency lease, so a retry can't take over a claim while the first request is still waiting for the provider.

**Tests:** `ProviderResilienceTests.Slow_provider_times_out_and_the_deposit_stays_pending`, `Retry_after_an_outage_reuses_the_deposit_and_sends_the_same_provider_key`, `Webhook_that_arrives_before_the_provider_responds_still_completes_the_deposit_once`.

## Provider is down

**What fails:** the provider refuses connections, keeps answering 5xx, 408 or 429, or fails often enough to open the circuit breaker (half of at least 10 calls in 30 seconds; it then stays open for 15 seconds).

**What the system does:**
- Retries as above. While the circuit is open, calls fail at once and nothing is sent to the provider.
- An outage never marks a deposit Failed. A timed-out attempt may have created the charge, and a Failed deposit would ignore the later `charge.succeeded`, so the customer would pay without being credited. The deposit stays Pending, and the API returns 503 `provider-unavailable` and releases the claim.
- Only a final 4xx other than 408 and 429 marks the deposit Failed. That returns 422 `deposit-rejected`, which is stored under the key.
- A retry whose key already belongs to a deposit with a different account, amount or currency gets 422 `idempotency-key-reuse`, and the provider isn't called.
- A retry whose deposit has meanwhile been resolved by a webhook gets 202 with the current state, and the provider isn't called.

**Tests:** `ProviderResilienceTests.Provider_503_is_retried_with_the_same_key_and_the_deposit_is_accepted`, `Provider_that_keeps_answering_429_gives_503_and_the_deposit_stays_pending`, `Open_circuit_fails_fast_without_calling_the_provider`, `Provider_rejection_marks_the_deposit_failed_and_returns_422`, `Retry_with_a_different_amount_after_an_outage_returns_422_without_calling_the_provider`, `Retry_that_finds_a_finished_deposit_returns_202_with_its_state_without_calling_the_provider`.

## Known gap: a deposit stuck in Pending with no charge

**What fails:** the provider is down, the API answers 503, and the client never retries.

**What the system does:** the deposit stays Pending with no charge id. No money moves: there are no ledger entries, and no charge exists unless one of the timed-out attempts created it, in which case its webhook still completes the deposit. Nothing in PayLedger resubmits it. A sweeper that finds Pending deposits older than a few minutes and calls the provider again, with the deposit id as the key, would close this gap. I haven't built it.

**Tests:** the Pending state is checked by `Provider_that_keeps_answering_429_gives_503_and_the_deposit_stays_pending` and `Slow_provider_times_out_and_the_deposit_stays_pending`. There is no sweeper, so nothing tests one.

## Webhook arrives twice

**What fails:** the provider sends the same event again, because our 200 got lost or because it retries on its own, sometimes concurrently.

**What the system does:** the event id goes into `ProcessedWebhookEvents` as the first write of the transaction that also changes the deposit, the ledger entries and the balances. A known id gets 200 straight away. A concurrent delivery of the same event waits on the event key and gets a unique violation once the first one commits, so it returns 200 without touching the deposit or any account. Money moves once.

**Tests:** `ProviderWebhookTests.Replayed_webhook_returns_200_and_credits_once`, `Parallel_deliveries_of_the_same_event_credit_once_without_touching_the_accounts`.

## Deadlock between webhook deliveries

**What fails:** two webhook transactions lock the same rows in opposite orders and SQL Server kills one with error 1205. This happened with duplicate deliveries before the event id was written first; see the postmortem from 2026-12-04.

**What the system does:** the write order prevents the known cycle: the event key is locked first, and only the one delivery that owns it goes on to lock the deposit and the accounts. If a deadlock happens anyway, `OptimisticRetry` treats it like a rowversion conflict: the victim's transaction is already rolled back, so it waits a jittered moment and runs again, up to 5 attempts. After that the webhook returns 503 and the provider delivers it again.

**Tests:** `ProviderWebhookTests.Parallel_deliveries_of_the_same_event_credit_once_without_touching_the_accounts`, which also asserts that no retry was needed.

## Webhook has a bad signature

**What fails:** someone posts a forged or altered event, an old captured one, or one signed with the wrong secret.

**What the system does:** 401 ProblemDetails with no detail. The reason (missing headers, timestamp outside 5 minutes, bad signature) is logged as a warning. Nothing is parsed or stored. See ADR 0007.

**Tests:** `ProviderWebhookTests.Webhook_with_a_bad_signature_returns_401_and_changes_nothing`, `Webhook_with_a_stale_timestamp_returns_401_and_changes_nothing`, and `WebhookSignatureTests`.

## Late, out-of-order or mismatched webhook

**What fails:** a `charge.failed` arrives after `charge.succeeded` for the same deposit, or an event's amount, currency or charge id doesn't match the deposit.

**What the system does:** only a Pending deposit can change. The event is recorded as processed and ignored with a 200, so the provider stops sending it. Mismatches are logged as errors. A charge id only counts as a mismatch when both the deposit and the event have one. A deposit that never got the provider's HTTP response takes the charge id from the event.

**Tests:** `ProviderWebhookTests.Late_event_for_a_finished_deposit_is_ignored`, `Webhook_with_a_different_charge_id_is_ignored`, `Webhook_with_a_different_amount_is_ignored`, `Webhook_for_a_deposit_without_a_charge_id_attaches_the_event_charge_and_resolves_it`.

## Webhook with an unknown deposit reference

**What fails:** a correctly signed event's reference isn't one of our deposit ids.

**What the system does:** 200 and a warning in the log. Nothing is recorded. Our deposit is committed before the provider hears about it, so an unknown reference can't become known later, and a 4xx or 5xx would only make the provider keep retrying.

**Test:** `ProviderWebhookTests.Webhook_with_an_unknown_deposit_reference_returns_200_and_changes_nothing`.

## Many deposits settle at once

**What fails:** nothing is broken, but every successful deposit debits the same settlement account for its currency, so concurrent webhooks conflict on its `rowversion`.

**What the system does:** the same bounded retry as transfers, 5 attempts with jitter. A webhook that still conflicts returns 503 and the provider delivers it again. Each deposit is credited once, and the settlement balance moves by exactly minus the total.

**Test:** `ProviderWebhookTests.Parallel_webhooks_for_different_deposits_each_credit_once_and_move_settlement_by_the_total`.
