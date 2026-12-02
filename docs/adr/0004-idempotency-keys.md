# 0004: Idempotency keys

## Status

Accepted

## Context

A client that times out on `POST /api/v1/transfers` can't tell whether the money moved, so it needs a safe way to retry. The rules: same key and same body replays the stored response, same key and a different body is 422, and same key while the first request is still running is 409. I looked at three designs: save the key only on success inside the business transaction, insert the key inside the business transaction and let duplicates wait on its lock, or claim the key first and complete it inside the business transaction.

## Decision

Claim, then complete. A request first inserts an `IdempotencyRecord` with status InProgress, keyed by (user, key), and commits it on its own. A duplicate hits the primary key, reads the record and answers 409, 422 or a replay. The transfer then marks the record Completed with the status code and body, in the same SaveChanges as the entries and balances. A completed record and moved money are always committed together.

The claim has a 30 second lease and a ClaimToken. If the process dies mid request, the key is stuck for at most 30 seconds, and then the next retry takes it over with a new token. A holder that lost its claim fails the token check when it saves and gets a 409, so money can't move twice.

The fingerprint is SHA-256 of the method, the route and the bound request serialized again, so whitespace and property order don't make a different body. I store 201 and the failures that won't change on retry: 404 for the destination, and 422 for insufficient funds or a currency mismatch. Validation errors and 429 never take a claim. A 409 after the retries run out, or a 5xx, releases the claim, so nothing is stored. A 409 because the key is still in progress never takes a claim, and a 409 because the claim was taken over releases nothing, since the claim now belongs to the other request.

Inserting inside the business transaction lost because a duplicate would wait on the key lock and then replay, so there is no way to say "in progress". Saving only on success lost because a retry couldn't tell a running request from a failed one.

## Consequences

- Keys are per user, so two customers can pick the same key.
- A failed transfer stays failed for its key. After a 422 for insufficient funds the client needs a new key.
- Idempotency records don't expire yet. A cleanup job comes later, and `CreatedAt` is there for it.
- A replay returns the exact stored bytes plus `Idempotent-Replayed: true`.
