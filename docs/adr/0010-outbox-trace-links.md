# 0010: Outbox trace links

## Status

Accepted

## Context

A webhook delivery is sent by the outbox dispatcher seconds or hours after the transfer or deposit that wrote its event, from a background loop with no request around it. When a subscriber reports a problem, I want to get from the delivery's trace to the request that caused it in one step. I looked at three options:
- A: store the request's trace context on `OutboxMessage` and give every delivery attempt a span link to it.
- A': store the same context but use it as the parent of the delivery span.
- B alone: put the event id on both spans as `payledger.event_id` and search for it.

## Decision

A, with B kept as well. A new nullable `TraceParent varchar(55)` column holds `Activity.Current.Id` when the event is written. A value that isn't a valid W3C traceparent is dropped and never fails the write. Every attempt gets its own root `webhook deliver` span with a link to that context. The dispatcher clears whatever span is current before it starts one, so the link is the only connection. Both spans also carry `payledger.event_id`.

A' lost because one trace would stretch over hours of retries and a dead letter, and each attempt would show up as a late child of a request that ended long ago. B alone lost because it's a two-step lookup by hand. It's still useful when the stored context points at a trace that was never sampled or has already expired.

Subscribers don't get our `traceparent`. They are third parties, the header isn't covered by the signature, and it would show them our trace ids and sampling decisions. `Webhook-Id` is their correlation handle. The provider client does send it, so FakeProvider's spans join the deposit trace in the dashboard. With a real processor I'd revisit that: it would most likely ignore the header, but it would still see our trace ids.

## Consequences

- 55 bytes more per outbox row, and one new migration.
- A link can point to a trace that is gone, and that only means the link leads nowhere.