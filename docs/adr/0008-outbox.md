# 0008: Outbox

## Status

Accepted

## Context

Subscribers want to hear about completed transfers and deposits. An event has to be recorded if and only if its business change commits, even when the process dies right after, and delivery is at least once: each subscription that is active when the event is expanded gets it until one attempt succeeds or the delivery is dead-lettered. With no active subscriptions an event goes nowhere. Container Apps can run several API instances. I looked at four ways: send the webhook after the commit, send it inside the transaction, use change data capture or a message broker, or write an outbox table.

## Decision

The business transaction writes an `OutboxMessage` (`transfer.completed`, `deposit.succeeded` or `deposit.failed`) next to the entries and balances, and never reads subscriptions. A dispatcher in each instance expands a message into one `WebhookDelivery` per active subscription in one transaction, then sends the deliveries with no transaction open. Both stages claim rows with one `UPDATE ... OUTPUT` under `UPDLOCK, READPAST` and without `ORDER BY`, so instances skip each other's rows, and the claim moves `NextAttemptAt` forward by a 60 second lease, so rows held by a dead instance come back by themselves. Retries live only in the dispatcher: 10 seconds doubling up to 1 hour, scaled by 50 to 100% jitter, and dead-lettered after 10 attempts. The HTTP client only has a 10 second timeout. Deliveries are signed like ADR 0007, with a secret per subscription, and carry the event id.

Sending after the commit lost because a crash between the two loses the event. Sending inside the transaction sends events for rollbacks and holds locks during a network call. CDC or a broker needs infrastructure I don't have yet. Writing one row per subscriber in the business transaction lost because it puts a subscription read on the transfer path. For claiming, holding row locks during the send blocks for up to 10 seconds, a single leader through `sp_getapplock` leaves all sending to one instance, and optimistic claims make the losing instances retry.

## Consequences

- Delivery is at least once. A lease that runs out mid-send can send an event twice, so subscribers dedupe on `Webhook-Id`.
- Events have no ordering guarantee. Claims don't order by `NextAttemptAt`, because the sort made one claim lock every due row (postmortem from 2026-12-05); every due row is still drained in the same run.
- Subscription secrets are stored in plain text, because signing needs them.
- A subscription only gets events that are expanded after it was created.
- Dead letters stay in the table with their last error. There is no replay endpoint or cleanup yet.