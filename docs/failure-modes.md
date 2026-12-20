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
- A dropped connection or a transient Azure SQL error is retried inside the request first (next section). The rest of this one is about a database that stays away.
- Before the commit: SQL Server rolls back the transaction, so no entry or balance changes. The API releases the claim and returns 503 `database-unavailable`, or 500 for a database error that isn't about the connection. A retry with the same key runs the transfer once.
- After the commit, but before the API hears back: the client gets an error, but the entries, the balances and the completed idempotency record were committed together. A retry with the same key replays the 201 and nothing moves twice.
- Down long enough that the claim can't be released either: the key answers 409 until its 30 second lease runs out. After that a retry takes the claim over and runs the transfer once.

**Tests:** `TransferFailureTests.Transfer_is_rolled_back_when_the_database_fails_before_commit`, `Transfer_committed_before_the_connection_dropped_is_replayed_on_retry`, `Key_stays_in_progress_until_the_lease_expires_when_the_database_is_down`.

## Connection drops during a request

**What fails:** Azure SQL moves the database or a network link breaks, and a connection drops before a commit, or after it but before the answer arrives.

**What the system does:** the work runs again inside the same request, from an empty change tracker, up to 6 times (ADR 0018). The client gets one normal answer.
- Dropped before the commit: nothing was saved, and the second run does the work.
- Dropped after the commit: the second run finds what the first one saved. A transfer or deposit returns its stored response, a provider webhook finds its event already stored, and the outbox finds its messages already expanded.
- Conflicts and deadlocks are counted across those runs, so a transfer still gives up with 409 after 5 of them. With 6 dropped connections in between, its work runs at most 11 times.
- A deadlock outside that loop, such as while taking the claim, is retried by EF Core like a dropped connection.
- Known gap: creating an account or a webhook subscription has no Idempotency-Key. If the answer to its commit is lost, the client gets a 500 although the row was saved. No money moves.

**Tests:** `ConnectionRetryTests.Transfer_whose_connection_drops_before_the_commit_runs_again_and_moves_money_once`, `Transfer_whose_connection_drops_after_the_commit_returns_the_stored_201_and_moves_money_once`, `Claim_that_committed_before_the_connection_dropped_goes_on_instead_of_blocking_its_key`, `Reclaim_that_committed_before_the_connection_dropped_goes_on_instead_of_blocking_its_key`, `Deposit_whose_connection_drops_after_both_commits_is_stored_and_charged_once`, `Provider_webhook_whose_connection_drops_credits_the_deposit_once`, `Deadlock_is_retried_by_optimistic_retry_only`, `Dropped_connection_does_not_give_a_conflicting_transfer_new_attempts`, `Transfer_runs_at_most_11_times_when_conflicts_and_dropped_connections_mix`, `Deadlock_while_taking_the_claim_is_retried_by_the_execution_strategy`, `Retry_settings_outside_their_range_stop_startup`, `Every_run_of_the_work_starts_with_an_empty_change_tracker`, `OutboxDispatcherTests.Expansion_whose_connection_drops_creates_each_delivery_once`.

## Azure SQL is paused

**What fails:** nobody used the dashboard for 15 minutes after the API stopped, so the free database paused (ADR 0021). On Azure its first logins don't fail: they wait. The first query worked about 61 seconds after the first try in two measurements, and after 48 in a third.

**What the system does:**
- SqlClient keeps trying inside one connection open for up to 100 seconds in Azure (`Connect Timeout`, ADR 0022). The dashboard's login waits up to 3 minutes (`Api:LoginTimeout`) and says so on the page, so the first sign-in is slow but works.
- If a 40613 does arrive, EF retries it for about 86 seconds (ADR 0018). On Azure it came once, in the outbox, 4 seconds after the resume, and EF retried it after 5 seconds.
- Someone who is already signed in gets "The PayLedger API isn't answering. Try again in a moment." after 15 seconds; "Dashboard: the API and the database sleep while a user is signed in" has the details.
- If the database still isn't back after 100 seconds, the API answers 503 `database-unavailable` with `Retry-After`.
- A deploy's migrate job waits the same way, so it doesn't fail because nobody used the dashboard before it.
- `/health/live` stays 200, and in Azure it's the only probe, so the platform doesn't restart an API that is waiting for SQL.

**Tests:** `DatabaseUnavailableTests.Login_waits_inside_one_connection_open_for_a_database_that_comes_back`, `Login_gets_a_503_once_the_connect_timeout_runs_out_for_a_database_that_stays_away`, `Login_succeeds_once_a_paused_database_has_resumed`, `Database_that_stays_paused_gets_a_503_while_liveness_stays_200`, `Unreachable_database_gets_a_503_and_readiness_reports_it`, `ConnectionRetryTests.Default_retries_wait_at_least_86_seconds_for_a_paused_database`, `DatabaseMigratorTests.Migrate_waits_for_a_paused_database_to_resume`, `LoginTests.Login_waits_for_the_api_only_as_long_as_the_login_timeout`, `Login_page_says_the_first_sign_in_can_be_slow_where_the_database_can_pause`, `AzureTimeoutTests`.

## Azure SQL's free allowance is used up

**What fails:** the database used its 100,000 free vCore seconds. It stays paused until the 1st of the next month. It's configured to pause and never to continue as a paid database.

**What the system does:** the API answers 503 at once, without retrying, and says the free allowance is used up and the database is back on the 1st. The dashboard shows that text. No data is lost. Nothing runs in the background until then: no outbox, no recovery, no reconciliation.

The error number, 42119, comes from user reports. Microsoft's pages don't name it, and I can't trigger it safely. If it's another number, the user gets the generic "isn't available right now" after the retries.

**Tests:** `DatabaseUnavailableTests.Used_up_free_allowance_gets_a_503_at_once_that_says_when_the_database_is_back`, `LoginTests.Login_shows_that_the_database_is_unavailable`.

## Reconciliation runs while transfers are in flight

**What fails:** nothing is broken, but reconciliation reads balances and entries while transfers are committing. A naive read could see a balance before a transfer and its entries after it, and report a mismatch that isn't real.

**What the system does:** every reconciliation query runs in one SNAPSHOT transaction, so the whole report reflects one committed state. An uncommitted transfer is left out, and reconciliation doesn't wait for it. A transfer that commits halfway through the run is left out of every query, not just the later ones. See ADR 0005.

**Tests:** `ReconciliationTests.Reconciliation_does_not_wait_for_or_report_an_uncommitted_transfer`, `Reconciliation_sees_one_snapshot_when_a_transfer_commits_between_its_queries`, `Reconciliation_during_parallel_transfers_never_reports_a_mismatch`.

## Database is down when the reconciliation job runs

**What fails:** SQL Server stops answering during a scheduled reconciliation run.

**What the system does:** the job logs an error and waits for the next tick, 15 minutes by default. When the failure comes from SQL Server, the log holds only the exception type and the SQL error number, because SQL Server's message can contain row values. Any other exception is logged with its stack trace. The API keeps running, because an unhandled exception in a background service would stop the host. On shutdown the job stops quietly and doesn't log the cancellation as an error.

**Tests:** `ReconciliationTests.Reconciliation_job_survives_a_database_failure_and_runs_again_next_time`, `Reconciliation_run_with_the_database_unreachable_logs_an_error_without_sql_server_text`, `Reconciliation_run_cancelled_by_shutdown_is_not_logged_as_an_error`, `ReconciliationJobTests.Job_stops_quietly_when_the_host_shuts_down`.

## Provider is slow

**What fails:** `POST /charges` takes longer than the attempt timeout (3 seconds, 15 seconds in total).

**What the system does:**
- The standard resilience handler cancels the attempt and retries up to 3 times with exponential backoff and jitter. Every attempt sends the deposit id as the provider's Idempotency-Key, so if the slow attempt did create a charge, the retry gets that same charge back.
- If every attempt times out, the deposit stays Pending with no charge id. The API releases the idempotency claim and returns 503 `provider-unavailable` with `Retry-After: 5`.
- A retry with the same Idempotency-Key finds the same deposit and, while the deposit is younger than 5 minutes, calls the provider again with the same key. After that the recovery worker owns it and the retry gets the deposit's current state (see "Provider has no charge for a deposit"). If a charge was created after all, its webhook still resolves the deposit, because webhooks match on our deposit id and not on the charge id.
- Startup fails unless the provider's total timeout is shorter than the 30 second idempotency lease, so a retry can't take over a claim while the first request is still waiting for the provider.

**Tests:** `ProviderResilienceTests.Slow_provider_times_out_and_the_deposit_stays_pending`, `Retry_after_an_outage_reuses_the_deposit_and_sends_the_same_provider_key`, `Webhook_that_arrives_before_the_provider_responds_still_completes_the_deposit_once`.

## Provider is down

**What fails:** the provider refuses connections, keeps answering 5xx, 408 or 429, or fails often enough to open the circuit breaker (half of at least 10 calls in 30 seconds; it then stays open for 15 seconds).

**What the system does:**
- Retries as above. While the circuit is open, calls fail at once and nothing is sent to the provider.
- An outage never marks a deposit Failed. A timed-out attempt may have created the charge, and a Failed deposit would ignore the later `charge.succeeded`, so the customer would pay without being credited. The deposit stays Pending, and the API returns 503 `provider-unavailable` and releases the claim.
- Only a 400 marks the deposit Failed. That returns 422 `deposit-rejected`, which is stored under the key. Any other status is handled like an outage (see the next section).
- A retry whose key already belongs to a deposit with a different account, amount or currency gets 422 `idempotency-key-reuse`, and the provider isn't called.
- A retry whose deposit has meanwhile been resolved by a webhook or the recovery worker gets 202 with the current state, and the provider isn't called.
- If the client never retries, the deposit isn't stuck: the recovery worker asks the provider about it once it's 5 minutes old. See the three sections below.

**Tests:** `ProviderResilienceTests.Provider_503_is_retried_with_the_same_key_and_the_deposit_is_accepted`, `Provider_that_keeps_answering_429_gives_503_and_the_deposit_stays_pending`, `Open_circuit_fails_fast_without_calling_the_provider`, `Provider_rejection_marks_the_deposit_failed_and_returns_422`, `Retry_with_a_different_amount_after_an_outage_returns_422_without_calling_the_provider`, `Retry_that_finds_a_finished_deposit_returns_202_with_its_state_without_calling_the_provider`, `DepositRecoveryRetryTests.Retry_just_under_the_minimum_age_still_calls_the_provider_with_the_same_key`, `Retry_after_the_worker_succeeded_the_deposit_returns_its_final_state_without_calling_the_provider`.

## Provider answers POST /charges with a status that isn't a decline

**What fails:** the provider, or something in front of it, answers the POST with a 4xx that says nothing about the charge. A wrong `Provider:BaseUrl` or path gives 404. A wrong key at a gateway gives 401 or 403. A request with the same key still in flight can give 409. FakeProvider answers 422 when it already holds a charge for this reference with other values.

**What the system does:**
- Only a 400 is a decline: FakeProvider checks the request before it makes a charge. Everything else counts as unavailable, because a charge may exist and money may move.
- The deposit stays Pending with no charge id. The API releases the idempotency claim, stores nothing under the key, logs an error naming the status, and returns 503 `provider-unavailable`. A same-key retry asks the provider again with the same provider key.
- Once the deposit is 5 minutes old, the recovery worker settles it like any other Pending deposit. If the URL is still wrong, its lookups get 404 too and the deposit stays Pending. Once it is fixed, a lookup either finds the charge or, past the grace period, fails a deposit that never got a charge.
- Startup fails unless `Provider:BaseUrl` ends with "/". Without it, the relative path `charges` replaces the URL's last segment, which turns every call into a 404.
- Before this, any 4xx other than 408 and 429 failed the deposit and stored a 422 under the key, so a wrong URL failed every deposit, and retries kept replaying that 422 after the fix (`docs/postmortems/2026-12-11-provider-4xx-failed-deposits.md`).

**Tests:** `ProviderResilienceTests.Provider_answer_that_is_not_a_decline_leaves_the_deposit_pending_and_returns_503` (401, 403, 404, 409 and 422; it failed on main with 422 for all five), `Provider_rejection_marks_the_deposit_failed_and_returns_422`, `ProviderOptionsTests.Provider_base_url_without_a_trailing_slash_stops_startup`.

## Webhook never arrives

**What fails:** a charge exists, but its webhook never gets through. The provider gave up after its retries, dropped it, or restarted and lost its queue. Or we answered every delivery with 401 (a wrong secret), 400, 503 (busy) or 500 (database down), and the provider stopped trying.

**What the system does:**
- The deposit stays Pending. Once it's 5 minutes old (`DepositRecovery:MinAge`), the recovery worker claims it, 20 at a time with `UPDLOCK, READPAST` and a 3 minute lease, and asks the provider with `GET /charges?reference=<deposit id>`, at most 4 lookups at a time.
- `succeeded` or `failed` is applied through the same `DepositResolver` as the webhook: deposit, entries, balances and outbox event in one transaction. `pending` is checked again after 30 to 60 seconds, doubling each time to at most 30 to 60 minutes. The jitter scales every delay to 50 to 100% of 1 minute, 2, 4 and so on up to 1 hour.
- If the webhook arrives at the same moment, both read the deposit as Pending. The second save conflicts on the deposit's rowversion, reloads, finds it finished and changes nothing. Money moves once.
- A webhook that was ignored because its amount, currency or charge id didn't match stays ignored. The worker checks the same fields, leaves the deposit Pending and logs an error.
- The Admin provider report lists a charge whose id differs from the one our deposit holds, for the same reference, under `ChargeIdMismatches`, at any age and whatever the statuses. Before, it only compared amount, currency and status, so a different charge with matching values went unreported (`docs/postmortems/2026-12-11-provider-report-charge-id.md`).
- In compose with `FAKEPROVIDER_WEBHOOK_DROP_RATE=1`, a 1 minute MinAge and a 10 second poll, the deposit turned Succeeded 69 seconds after it was made.

**Tests:** `DepositRecoveryTests.Deposit_whose_webhook_was_lost_is_succeeded_by_the_recovery_worker` (it failed against a worker that did nothing), `Deposit_the_provider_reports_failed_is_marked_failed`, `Deposit_the_provider_reports_pending_is_checked_again_after_the_backoff`, `Worker_that_loses_the_race_to_a_webhook_credits_nothing`, `Webhook_that_loses_the_race_to_the_worker_credits_nothing`, `Webhooks_and_the_worker_racing_on_10_deposits_credit_each_once`, `Two_workers_running_at_once_check_each_deposit_once`, `Second_worker_claims_other_deposits_while_a_claim_is_held_open`, `Worker_runs_at_most_the_configured_number_of_lookups_at_once`, `ProviderReconciliationTests.Charge_with_another_charge_id_for_the_same_reference_is_reported` and `Pending_deposit_and_a_pending_charge_with_another_charge_id_are_reported` (both failed on main).

## Provider down during recovery

**What fails:** while the worker or the Admin provider report asks about charges, the provider refuses connections, times out, answers anything but 2xx (404 too), sends a list we can't read, or the circuit breaker is open.

**What the system does:**
- The lookup counts as unavailable. The deposit stays Pending at any age, never Failed, and is checked again with the backoff above.
- Only an empty list means "no charge". A 404 is unavailable, because a wrong base URL or path answers 404 as well.
- Lookups use the same typed client and resilience handler as the POST, so they share its timeouts and circuit breaker.
- A run that fails on the database is logged with the exception type and SQL error number only, and the next run is a minute later.
- The provider report answers 503 `provider-unavailable` and reports nothing, because it can't tell missing from unknown.
- In compose with FakeProvider at failure rate 1, a deposit that got a 503 was still Pending 2 minutes 40 seconds after it was made, past the 2 minute grace period of that run. After FakeProvider came back, the next check failed it as below.

**Tests:** `DepositRecoveryTests.Provider_down_leaves_the_deposit_pending_and_never_failed` (503, 404 and a timeout, past the grace period), `Open_circuit_leaves_the_deposit_pending_without_asking_the_provider` (it failed with the circuit kept closed), `ProviderLookupTests.Lookup_answered_with_an_error_status_is_unavailable_not_not_found`, `Lookup_with_an_answer_we_cannot_trust_is_unavailable`, `DepositRecoveryTests.Recovery_run_with_the_database_unreachable_logs_an_error_without_sql_server_text`, `ProviderReconciliationTests.Report_returns_503_when_the_provider_is_down`.

## Provider has no charge for a deposit

**What fails:** the provider answers the lookup with an empty list.

**What the system does:**
- No charge id: the provider never accepted a charge, so no money moved. The deposit stays Pending until it's 15 minutes old (`DepositRecovery:NotFoundGrace`) and then fails with `provider_charge_not_found` and a `deposit.failed` event.
- From 5 minutes on, a same-key retry of the POST doesn't call the provider. It gets 202 with the deposit's current state, Failed after the worker failed it. Startup requires the grace period to be at least MinAge plus the provider's 15 second total timeout, so no POST of ours can still be in flight when the worker decides. A first request that completed replays its stored 202.
- A charge id: the provider accepted this charge, so money may have moved. The deposit stays Pending, every check logs an error, and the checks back off to one every 30 to 60 minutes. It counts in `deposits_pending_overdue` and shows as `MissingAtProvider` in the Admin provider report. Resolving it is manual.
- If the charge shows up after the deposit failed, from a provider acting on a request long after it timed out, its webhook gets 200, is ignored, logs an error and never credits the account. The provider report lists it as a status mismatch.

**Tests:** `DepositRecoveryTests.Unknown_deposit_stays_pending_within_the_grace_period`, `Unknown_deposit_without_a_charge_id_is_failed_after_the_grace_period`, `Unknown_deposit_with_a_charge_id_stays_pending_past_the_grace_period`, `Late_charge_after_a_not_found_failure_never_credits`, `DepositRecoveryRetryTests.Retry_for_a_pending_deposit_older_than_the_minimum_age_returns_its_state_without_calling_the_provider` and `Retry_while_the_worker_holds_the_claim_does_not_call_the_provider` (both failed against the old executor), `Retry_after_the_worker_failed_the_deposit_returns_its_final_state_without_calling_the_provider`, `Replay_of_a_completed_first_request_after_recovery_returns_the_stored_response_without_calling_the_provider`, `ProviderReconciliationTests.Charge_that_appears_after_a_not_found_failure_is_a_status_mismatch`, `Deposit_the_provider_does_not_know_is_missing_at_the_provider`.

## FakeProvider stops before it sends its webhook

**What fails:** the FakeProvider keeps its charges in memory. If it crashes or a deploy replaces it in the 2 seconds between a charge and its webhook, both are gone. Scaling to zero doesn't cause this by itself, because an app stops 5 minutes after its last request.

**What the system does:** the deposit has a charge id, so the recovery worker can't tell "the provider lost it" from "money moved". It leaves the deposit Pending, logs an error on each check and counts it as overdue. A person resolves it. I don't build a fix: a real provider doesn't forget charges.

The Admin provider report also lists older, finished deposits as missing at the provider after the FakeProvider has stopped once. That is expected (runbook).

**Tests:** `DepositRecoveryTests.Unknown_deposit_with_a_charge_id_stays_pending_past_the_grace_period`, `ProviderReconciliationTests.Deposit_the_provider_does_not_know_is_missing_at_the_provider`.

## Webhook arrives twice

**What fails:** the provider sends the same event again, because our 200 got lost or because it retries on its own, sometimes concurrently.

**What the system does:** the event id goes into `ProcessedWebhookEvents` as the first write of the transaction that also changes the deposit, the ledger entries and the balances. A known id gets 200 straight away. A concurrent delivery of the same event waits on the event key and gets a unique violation once the first one commits, so it returns 200 without touching the deposit or any account. Money moves once.

**Tests:** `ProviderWebhookTests.Replayed_webhook_returns_200_and_credits_once`, `Parallel_deliveries_of_the_same_event_credit_once_without_touching_the_accounts`.

## Deadlock between webhook deliveries

**What fails:** two webhook transactions lock the same rows in opposite orders and SQL Server kills one with error 1205. This happened with duplicate deliveries before the event id was written first; see the postmortem from 2026-12-04.

**What the system does:** the write order prevents the known cycle: the event key is locked first, and only the one delivery that owns it goes on to lock the deposit and the accounts. If a deadlock happens anyway, `OptimisticRetry` catches it before EF Core's own retries see it and treats it like a rowversion conflict: the victim's transaction is already rolled back, so it waits a jittered moment and runs again, up to 5 attempts. After that the webhook returns 503 and the provider delivers it again.

**Tests:** `ProviderWebhookTests.Parallel_deliveries_of_the_same_event_credit_once_without_touching_the_accounts`, which also asserts that no retry was needed. `ConnectionRetryTests.Deadlock_is_retried_by_optimistic_retry_only` covers the retry, on a transfer.

## Webhook has a bad signature

**What fails:** someone posts a forged or altered event, an old captured one, or one signed with the wrong secret.

**What the system does:** 401 ProblemDetails with no detail. The reason (missing headers, timestamp outside 5 minutes, bad signature) is logged as a warning. Nothing is parsed or stored. See ADR 0007.

**Tests:** `ProviderWebhookTests.Webhook_with_a_bad_signature_returns_401_and_changes_nothing`, `Webhook_with_a_stale_timestamp_returns_401_and_changes_nothing`, and `WebhookSignatureTests`.

## Late, out-of-order or mismatched webhook

**What fails:** a `charge.failed` arrives after `charge.succeeded` for the same deposit, or an event's amount, currency or charge id doesn't match the deposit.

**What the system does:** only a Pending deposit can change. The event is recorded as processed and ignored with a 200, so the provider stops sending it. Mismatches are logged as errors, and so is a `charge.succeeded` for a Failed deposit, because the customer may have paid without being credited. A charge id only counts as a mismatch when both the deposit and the event have one. A deposit that never got the provider's HTTP response takes the charge id from the event.

**Tests:** `ProviderWebhookTests.Late_event_for_a_finished_deposit_is_ignored`, `Webhook_with_a_different_charge_id_is_ignored`, `Webhook_with_a_different_amount_is_ignored`, `Webhook_for_a_deposit_without_a_charge_id_attaches_the_event_charge_and_resolves_it`.

## Webhook with an unknown deposit reference

**What fails:** a correctly signed event's reference isn't one of our deposit ids.

**What the system does:** 200 and a warning in the log. Nothing is recorded. Our deposit is committed before the provider hears about it, so an unknown reference can't become known later, and a 4xx or 5xx would only make the provider keep retrying.

**Test:** `ProviderWebhookTests.Webhook_with_an_unknown_deposit_reference_returns_200_and_changes_nothing`.

## Many deposits settle at once

**What fails:** nothing is broken, but every successful deposit debits the same settlement account for its currency, so concurrent webhooks conflict on its `rowversion`.

**What the system does:** the same bounded retry as transfers, 5 attempts with jitter. A webhook that still conflicts returns 503 and the provider delivers it again. Each deposit is credited once, and the settlement balance moves by exactly minus the total.

**Test:** `ProviderWebhookTests.Parallel_webhooks_for_different_deposits_each_credit_once_and_move_settlement_by_the_total`.

## Process crashes after the commit

**What fails:** the API process stops after a transfer or deposit commits but before its webhook goes out, or while a delivery is being sent.

**What the system does:**
- The event is a row in `OutboxMessages`, committed in the same transaction as the money change, so it can't be lost. The next dispatcher run, in this instance after a restart or in another one, expands and sends it. If the money change rolls back, there is no event.
- Expanding a message into deliveries is one transaction. A crash halfway rolls it back, the message is claimed again, and the unique key on message and subscription keeps it to one delivery per subscriber.
- A crash after a delivery was claimed leaves it under a 60 second lease. When the lease runs out, the next run claims it again and sends it as the next attempt. If the first send did reach the subscriber, it gets the event twice with the same `Webhook-Id`.
- A graceful stop, such as a scale-in, is not a crash. It only stops new claims. Sends that already started finish within the delivery timeout, and their results are saved, so a delivery the subscriber accepted isn't sent again. The delivery timeout is capped at 20 seconds to stay under the host's 30 second shutdown timeout.

**Tests:** `OutboxDispatcherTests.Message_is_not_lost_when_the_process_stops_after_the_commit_before_sending`, `Delivery_claimed_by_a_dispatcher_that_died_is_sent_after_the_lease_expires`, `Shutdown_lets_a_send_in_flight_finish_and_records_its_result`, `OutboxWriteTests.Transfer_rolled_back_by_a_database_failure_writes_no_outbox_message`.

## Subscriber is down

**What fails:** a subscriber doesn't answer within 10 seconds, refuses the connection, or answers anything other than 2xx.

**What the system does:** the attempt counts as failed and the delivery is scheduled again after 10, 20, 40 seconds and so on, up to 1 hour, each scaled to 50 to 100% by jitter. Every retry sends the same body and `Webhook-Id` with a fresh timestamp and signature. Each subscriber has its own delivery row, so the others get the same event straight away. The HTTP client doesn't retry on its own and has no circuit breaker.

**Tests:** `OutboxDispatcherTests.Failed_delivery_is_retried_with_exponential_backoff_and_the_same_event_id`, `Slow_subscriber_times_out_and_counts_as_a_failed_attempt`, `Failing_subscriber_does_not_hold_up_another_subscriber`.

## Subscriber keeps failing

**What fails:** a subscriber fails all 10 attempts, which with the default backoff takes between about 43 and 85 minutes.

**What the system does:** the delivery becomes DeadLettered, keeps its last error, and is logged as an error with the delivery, event and subscription ids. Nothing sends it again, and there is no replay endpoint yet. An Admin can deactivate the subscription with `DELETE /api/v1/webhook-subscriptions/{id}`, which cancels its pending deliveries that no dispatcher holds. A delivery that is being sent at that moment may already have reached the subscriber, so it records its real outcome: Delivered if the attempt succeeds, and if it fails, the next claim sees the inactive subscription and cancels it without sending. A delivery created in the same moment as the DELETE is cancelled the same way.

**Tests:** `OutboxDispatcherTests.Delivery_that_keeps_failing_is_dead_lettered_after_the_maximum_attempts`, `Delivery_for_a_deactivated_subscription_is_cancelled_without_sending`, `WebhookSubscriptionsApiTests.Deleting_a_subscription_cancels_its_pending_deliveries`, `Deleting_a_subscription_while_a_delivery_is_in_flight_records_its_real_outcome`.

## Two instances dispatch at once

**What fails:** nothing is broken, but Container Apps can run several API instances, each with its own dispatcher.

**What the system does:** both stages claim rows with `UPDLOCK, READPAST`, so each instance skips rows another one is claiming and takes other due rows instead. A claim pushes `NextAttemptAt` out by the lease, so the claimed rows aren't due for anyone else. The claims don't order by `NextAttemptAt`: with the sort, one claim locked every due row and a second instance got nothing (postmortem from 2026-12-05). Every due row is still drained in the same run. Each event is expanded once and each delivery sent once, unless a lease runs out mid-send as above. A dispatcher that finds its claim taken over drops its result and logs a warning.

**Tests:** `OutboxDispatcherTests.Two_dispatchers_running_at_once_expand_and_send_each_event_once`, which also checks that both dispatchers delivered something, `Second_dispatcher_expands_other_messages_while_a_claim_is_held_open`, `Second_dispatcher_claims_other_deliveries_while_a_claim_is_held_open`.

## Database is down during dispatch

**What fails:** SQL Server stops answering while the dispatcher claims, expands or saves a result.

**What the system does:** the run is logged as an error and the next tick, 1 second later, tries again. A SQL Server failure is logged with its exception type and SQL error number only, and any other exception with its stack trace. The API keeps running. An expansion rolls back as a whole. A delivery whose result couldn't be saved stays claimed until its lease runs out and is then sent again.

**Tests:** `OutboxDispatcherTests.Dispatcher_survives_a_database_failure_and_delivers_on_the_next_run`, `Dispatcher_run_with_the_database_unreachable_logs_an_error_without_sql_server_text`, `Dispatcher_run_that_fails_with_a_non_sql_exception_logs_it_with_the_exception`.

## Subscriber URL points inside our network

**What fails:** a subscription URL, or the address its host name resolves to, is this machine, a private network or the cloud metadata endpoint.

**What the system does:**
- Creating a subscription doesn't resolve DNS. It returns 400 for a URL that isn't absolute http or https, has userinfo or a fragment, or is longer than 2048 characters. Unless the host is allowlisted, it also rejects http, `localhost` and names ending in `.localhost`, `.local` or `.internal`, single-label hosts such as `sql`, and IP literals in loopback, private, link-local, CGNAT, unique-local, multicast or unspecified ranges (IPv4-mapped IPv6 literals are checked as IPv4).
- A public-looking DNS name that resolves inside the network passes creation and is only caught when sending. The client resolves the host once, refuses the connection if any address falls in those ranges, and connects to the exact address it checked. It doesn't follow redirects or use a proxy. A blocked attempt fails like any other.
- Hosts in `Webhooks:InsecureHostAllowlist` skip both checks and may use http. It's empty by default. `appsettings.Development.json` sets `localhost`, and compose sets `fakeprovider`.

**Tests:** `OutboxDispatcherTests.Delivery_to_a_private_address_is_blocked_at_connect_time`, `WebhookSubscriptionsApiTests.Subscription_url_with_a_private_or_internal_host_is_rejected`, `SubscriberUrlPolicyTests`, `BlockedAddressesTests`.

## Telemetry backend is down

**What fails:** the OTLP endpoint (the Aspire Dashboard in compose) is stopped, refuses connections, or accepts them and never answers.

**What the system does:**
- Requests never wait on telemetry. Spans and log records go into in-memory queues, and background threads export them. Each export call gives up after 3 seconds (`OTEL_EXPORTER_OTLP_TIMEOUT`, 10 seconds by default).
- Spans: a queue of 2048, exported every 5 seconds in batches of up to 512. Logs: a queue of 2048, exported every second in batches of up to 512. Metrics are read and exported every 60 seconds, every 10 in compose.
- When a queue is full, new spans or log records are dropped, not buffered. The drops are only counted on the SDK's EventSource. Memory stays bounded, and the data from the outage is lost.
- Nothing depends on the dashboard to start. In compose the api has no `depends_on` on it.
- Shutdown flushes each of the 3 providers once, and each flush is bounded by the export timeout. With an endpoint that never answers, stopping the host took 8.6 seconds in the test, against the 30 second shutdown timeout. With a refused connection it took well under a second.

**Tests:** `TelemetryBackendTests.Api_keeps_serving_and_shuts_down_in_time_when_the_telemetry_backend_is_down`, for a black hole and a refused port: 20 transfers all return 201, `/health/ready` returns 200, the black hole saw export connections, and the host stops in under 15 seconds.

## Outbox backlog can't be counted

**What fails:** SQL Server doesn't answer when `OutboxPendingMonitor` counts pending outbox messages and deliveries for `outbox_pending`.

**What the system does:** the monitor logs a warning with the exception type and SQL error number, and the gauge reports nothing until the next count works, rather than the last number. It counts at startup and then every 15 seconds per instance (`Telemetry:OutboxPendingInterval`), with one query. Both halves read only the filtered pending indexes: 2 logical reads each right after the index was built, and about 120 to 130 after more churn, at 200,000 processed messages and deliveries, against about 23,700 when the message half scanned the clustered index before `ProcessedAt` was included (postmortem from 2026-12-05). Every instance reports the same global count, so a dashboard or an alert has to aggregate instances with max, not sum.

**Tests:** `OutboxPendingTests.Outbox_pending_reports_nothing_after_a_failed_count`, `Outbox_pending_is_counted_at_startup_without_waiting_for_an_interval`, and `OutboxQueryPlanTests.Pending_count_reads_only_the_pending_rows_of_a_large_outbox` for the cost of the count.

## Dashboard: API is down or slow

**What fails:** the API refuses connections, takes longer than the attempt timeout, or answers 5xx while the dashboard calls it.

**What the system does:**
- The typed client uses the standard resilience handler: 5 seconds per attempt, 15 in total, 2 retries with jitter, then a circuit breaker. 429 is neither retried nor counted by the breaker, because the breaker is shared by every dashboard user and a 429 is one user's rate limit.
- The page says "The PayLedger API isn't answering" and shows the dashboard's own trace id, so the failed call can be found. No exception or stack trace reaches the page.
- A retry inside the client resends the same request, so the same Idempotency-Key. A transfer that got no answer keeps its key too, so pressing Send again has three outcomes, all proven in `TransferFailureTests`: the API rolled back and released the claim, so the transfer runs once; it committed before the connection dropped, so the stored 201 is replayed; or the database was down and the release failed too, so Send again gets 409 until the 30 second lease expires, and then runs the transfer once.
- The app refuses to start if the total timeout isn't shorter than the API's 30 second idempotency lease, so one click always ends before another request could take over the claim.

**Tests:** `PageTests.Api_down_shows_that_it_is_not_answering_with_a_trace_id_and_no_stack_trace`, `Slow_api_shows_that_it_is_not_answering`, `LoginTests.Login_with_the_api_down_says_so_without_a_stack_trace`, `ApiClientResilienceTests.Transfer_retried_after_a_503_sends_the_same_idempotency_key`, `Transfer_answered_409_or_429_is_not_retried`, `Total_timeout_as_long_as_the_idempotency_lease_stops_startup`, `NewTransferTests.Retry_after_no_answer_sends_the_same_idempotency_key`.

## Dashboard: token expired

**What fails:** the API token reaches its 1 hour expiry, or the user signs out in another tab.

**What the system does:** the dashboard session ends at the token's expiry, because there's no refresh token. The next page load, or the next API call that gets a 401, removes the session and redirects to `/login?expired=true`, which says "Your session has expired. Sign in again." An open interactive page checks its session every minute and redirects the same way, even if the user doesn't click. Signing out removes the session on the server, so a copied cookie stops working at once.

**Tests:** `SessionTests.Session_past_the_token_expiry_sends_the_user_to_login_with_a_message`, `Api_401_sends_the_user_to_login_with_a_message_and_ends_the_session`, `Signing_out_makes_a_copied_cookie_useless`, `NewTransferTests.Unauthorized_answer_sends_the_user_to_login`, `AccountHistoryTests.Unauthorized_history_ends_the_session`, `SessionRevalidationTests.Open_page_whose_session_turns_anonymous_reloads_into_the_login_page`. That last one raises the anonymous state directly, the way the revalidating provider does after its one-minute check; the timer itself is framework code and isn't tested.

## Dashboard: circuit lost during a transfer

**What fails:** the browser loses its connection to the server while a transfer is in flight, or the user reloads the tab.

**What the system does:**
- The POST isn't cancelled with the page, so the transfer finishes on the API instead of being cut off halfway.
- Idempotency-Keys are kept per session for an hour, not per circuit. The same values get the same key until a final answer (201, 400, 404 or 422) has been shown on a connected circuit. If the answer arrived while the circuit was down, sending the same values again reuses the key, and the API replays it as "Already sent". That holds for the whole hour because the API keeps a completed idempotency record forever: there is no retention or cleanup job yet, and the only delete removes an unfinished claim (ADR 0004).
- A short disconnect that reconnects to the same circuit keeps the page, its values and its key.

**Tests:** `TransferKeyStoreTests.Same_values_reuse_the_key_while_the_outcome_is_unknown`, `Same_values_after_a_definite_answer_was_seen_get_a_new_key`, `Key_expires_an_hour_after_it_was_made`, `NewTransferTests.Answer_that_arrives_while_the_circuit_is_down_keeps_the_key_for_the_same_values`, `Replayed_transfer_says_no_money_moved_again`. The disconnect is simulated through the circuit handler in bUnit; a real dropped WebSocket isn't automated.

## Dashboard: the Web app scaled to zero

**What fails:** nobody used the dashboard for 5 minutes, so Azure stopped its only replica. Sessions, the Data Protection keys and the transfer form's keys were in its memory.

**What the system does:**
- The next request starts a new replica, which takes a few seconds. Everyone has to sign in again. A login form that was already open fails its antiforgery check once and works after a reload. On Azure, the first `GET /login` with a cookie from the previous process logged an antiforgery error, and the page and the sign-in after it still worked.
- **The key of an unknown transfer is gone.** If a transfer got no answer, and the user sends the same values again after the Web app stopped, it goes out with a new Idempotency-Key. If the first one did go through, money moves twice. Check the account's history before sending it again. I don't build a fix in this step (ADR 0016).

The opposite also happens: a bot, or maybe a forgotten tab, keeps the Web app awake. All month that is 13.39 EUR after the free grant. During the trial credit the worst case is that the credit runs out and the apps stop. The runbook says how to find it and stop it.

**Tests:** `TransferKeyStoreTests.Key_expires_an_hour_after_it_was_made` shows the same effect for a key that is too old. A new process having an empty store isn't tested.

## Dashboard: the API and the database sleep while a user is signed in

**What fails:** the user is still signed in and the Web app is awake, but the API stopped about 7.5 minutes after its last request and the database 15 minutes after that. The next click wakes both: about 15 to 30 seconds for the API, then about a minute for the database.

**What the system does:**
- Each call waits 5 seconds and is tried 3 times. After 15 seconds the page says "The PayLedger API isn't answering. Try again in a moment." with its trace id.
- A transfer has written nothing yet: the API reads the account before it claims the key, and that read is what waits. The cancelled call reaches the API (Azure logged such calls as 499), and SqlClient stops waiting for it. The form keeps the Idempotency-Key, so Send again is safe.
- If the API went on anyway and its claim was taken over by the retry, its token no longer matches and it moves nothing. Money moves once.
- The wake-up goes on without the user: the API's background workers keep connecting. Trying again works once both are up, about a minute and a half after the first click. A few failed calls don't open the circuit breaker, which needs 100 calls.

**Tests:** `PageTests.Api_that_wakes_up_after_the_first_click_answers_the_next_one`, `Slow_api_shows_that_it_is_not_answering`, `IdempotencyTests.Transfer_whose_claim_is_taken_over_while_it_waits_for_a_connection_moves_money_once`, `Transfer_whose_claim_is_taken_over_after_it_read_the_claim_moves_money_once`, `NewTransferTests.Retry_after_no_answer_sends_the_same_idempotency_key`.

## Dashboard: the BFF answers 401 in the WebAssembly page

**What fails:** the account page runs in WebAssembly, which happens only after a full load with the runtime cached (ADR 0012), and its session is gone. The token expired, the user signed out in another tab, the Web app restarted (sessions live in its memory), or the API answers 401 to the BFF.

**What the system does:**
- Every `/bff` call without a valid session gets a 401 ProblemDetails, never a 302. `fetch` follows redirects, so a 302 would hand the page the login form instead of JSON.
- When the API answers 401, the BFF signs the session out first. The session leaves the store and the cookie is cleared, so the next call, or any page load, is anonymous.
- The page does a full reload to `/login?expired=true&returnUrl=<this page>`. It can't navigate inside WebAssembly, because the login page is static SSR on the server. The return URL is always a path on this site, and the login page sends anything else to `/`.
- Unlike a Server page, a page in WebAssembly doesn't check its session every minute. It finds out on its next call, when the user presses Next or Previous.
- Checked by hand in Brave: after a sign-out in another tab, Previous in the WebAssembly page did a full reload to `/login?expired=true&returnUrl=%2Faccounts%2F<id>`, which said "Your session has expired. Sign in again."

**Tests:** `BffTests.Anonymous_call_returns_401_problem_not_a_redirect`, `Call_after_the_session_expired_returns_401`, `Api_401_ends_the_session_and_returns_401`, `BffHistoryClientTests.Unauthorized_answer_is_flagged`, `AccountHistoryTests.Unauthorized_on_the_next_page_ends_the_session`, `BrowserSessionExpiryTests.Reloads_into_the_login_page_with_the_current_page_as_return_url`, `LoginPageTests.Return_url_is_always_a_path_on_this_site`, `LoginTests.Login_with_an_off_site_return_url_lands_on_the_home_page`.

## Dashboard: API is down while the page runs in WebAssembly

**What fails:** the API refuses connections, times out or answers 5xx while the account page runs in WebAssembly, which happens only after a full load with the runtime cached (ADR 0012).

**What the system does:**
- The BFF calls the API through the same typed client as the Server pages, so the same resilience handler applies: 5 seconds per attempt and 15 in total, up to 2 retries of transient failures with exponential backoff from 200 ms and jitter, and the circuit breaker shared by all users, which opens for 15 seconds when at least half of 10 or more calls in 30 seconds fail.
- With no usable answer, the BFF answers 502 with "The PayLedger API isn't answering." and the BFF request's trace id. The page shows that title and trace id, and no exception text reaches the browser.
- An API answer with a ProblemDetails, such as 404 for someone else's account, passes through with the API's status, title and traceId.
- If the Web app itself doesn't answer within 20 seconds, the page says "The dashboard server isn't answering." without a trace id, because nothing in the browser records traces. The 20 seconds is the WebAssembly HttpClient's timeout. It stays above the BFF's 15 second total to the API, so a slow API still comes back as the BFF's 502.
- A failed Next or Previous keeps the page that was already shown and adds the error above it.

**Tests:** `BffTests.Api_down_returns_502_problem_with_a_trace_id`, `Another_users_account_returns_404_as_the_api_says`, `BffHistoryClientTests.Problem_keeps_the_title_and_trace_id`, `No_answer_says_the_dashboard_server_is_not_answering`, `Hanging_dashboard_server_times_out_as_not_answering`, `AccountHistoryTests.Failed_next_keeps_the_page_and_shows_the_problem`, `Dashboard_server_down_says_so`.

## Known gap: WebAssembly assets fail to load

**What fails:** the browser can't load the WebAssembly runtime or the account page's assembly. The image shipped without them, or a request for a `_framework` file fails.

**What the system does:**
- CI runs the published web image and fails unless the image has `_framework/dotnet.js`, `dotnet.native.<fingerprint>.wasm` and `PayLedger.Web.Client.<fingerprint>.wasm`, and the running container serves each one with 200 and `text/javascript` or `application/wasm`. Against main's image, which has no Client, the check exited 1 on all three. Against a copy of the new image without the Client assembly, it exited 1 on that file only.
- In a browser, checked by hand in Brave on the compose stack. The runtime had loaded once before, so its resource hash was in localStorage. With DevTools blocking `*_framework/*.wasm`, a full load of the account page showed the prerendered first page and then the "Something went wrong on this page. Reload" bar. 48 `.wasm` requests were blocked, and the console had 63 `TypeError: Failed to fetch` errors from `dotnet.js`. Next did nothing.
- The gap: no `/_blazor` WebSocket opened, so the page didn't fall back to Server. It stayed a prerendered page that can't page through history.

**Tests:** `tools/smoke/check-web-assets.sh` with `WEB_IMAGE` in the CI image step. The browser behaviour above is a manual check.

## Known gap: dashboard logins share one rate limit

**What fails:** many people sign in to the dashboard within a minute, or someone hammers the login form.

**What the system does:** the API allows 10 token requests a minute per address, and the 11th gets "Too many sign-in attempts. Try again in N seconds."
- In Azure the gap is closed. The Web app passes on the browser's address, and the API believes it because it comes through a trusted proxy, so each browser has its own limit (ADR 0019).
- In Compose it stays. No proxy is trusted there, so every login counts for the Web app's address and all dashboard users share one limit. Docker Desktop shows every browser as one address anyway.

**Tests:** `LoginTests.Login_rate_limit_says_when_to_try_again`, `ForwardedClientAddressTests.Two_dashboard_users_behind_trusted_proxies_get_separate_login_limits`, `Address_a_caller_wrote_in_front_of_its_own_is_ignored`, `Address_from_an_untrusted_proxy_is_ignored`, `ReverseProxyTests.Login_tells_the_api_the_address_the_trusted_ingress_saw`, `Login_ignores_the_address_an_untrusted_caller_claims`.
