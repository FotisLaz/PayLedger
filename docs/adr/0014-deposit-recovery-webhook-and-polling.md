# 0014: Deposit recovery with webhooks and polling

## Status

Accepted

## Context

Since Step 5 a deposit only leaves Pending through the provider's webhook or a same-key retry of its request. A lost webhook, a rejected one or a client that never retries after a 503 leaves it Pending for good, and nothing compared our deposits with the provider's charges. I looked at three ways: webhooks only, polling only, or both.

## Decision

Both. The webhook stays the fast path. A `BackgroundService` in each instance claims deposits that are still Pending 5 minutes after creation, 20 at a time with `UPDLOCK, READPAST` and a 3 minute lease, like the outbox (ADR 0008). It asks the provider with `GET /charges?reference={depositId}`, at most 4 lookups at a time, and applies the answer through the same `DepositResolver` as the webhook. A deposit can't move money twice: only a Pending deposit changes, and its rowversion makes the later of two concurrent saves reload and find it finished. Anything else is checked again after 30 to 60 seconds, doubling each time to at most 30 to 60 minutes.

- An outage, a timeout or any non-2xx answer (404 too) leaves the deposit Pending. Only an empty list means "no charge", so a wrong URL can't fail deposits.
- No charge and no charge id: Failed with `provider_charge_not_found` once the deposit is 15 minutes old. From 5 minutes on, a same-key retry no longer calls the provider, and 15 minutes is more than 5 plus the provider's 15 second timeout, so no POST of ours can still be in flight.
- No charge but a charge id: the provider accepted it, so money may have moved. It stays Pending, logs an error and shows in `deposits_pending_overdue` and the Admin provider report.

Webhooks only lost because they leave every lost webhook stuck. Polling only lost because a successful deposit would wait up to a poll interval, and every deposit would cost a provider call. Charging the card again for a deposit the provider doesn't know lost too: it charges minutes or hours after the customer saw a 503, maybe after they made a new deposit.

## Consequences

- A charge that appears after its deposit failed never credits the account. The webhook is ignored with an error log, and the provider report lists it as a status mismatch. Fixing it is manual.
- Each instance polls every minute. In Azure that keeps a serverless database awake, but so does the outbox's 1 second poll, so Step 10 has to set both.
- The provider report only reports. It caps a window at 31 days, 10,000 deposits, 10,000 charges and 200 direct lookups.
