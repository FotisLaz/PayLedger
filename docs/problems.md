# Problem types

The API returns errors as ProblemDetails (RFC 9457). These are the `type` values specific to PayLedger. Other errors use the standard type for their status code.

## insufficient-funds

Status 422. The transfer would take the source account below its overdraft limit, which is 0 unless the account has one. No money moved. The response is stored under the Idempotency-Key, so a retry with the same key gets the same 422. Add funds, then send the transfer with a new key.

## currency-mismatch

Status 422. The request's currency isn't the currency of the source or destination account, or the two accounts use different currencies. There is no FX. No money moved, and the response is stored under the key like the one above.

## idempotency-key-reuse

Status 422. This user already sent a different request with the same Idempotency-Key. The first request isn't affected. Use a new key for a new request. This response isn't stored.

## deposit-rejected

Status 422. The card provider refused the request with a 400, which it answers before it makes a charge. The deposit is Failed and no money moved. No other status counts as a no (see `provider-unavailable`). The response is stored under the Idempotency-Key, so a retry with the same key gets the same 422. Send a new deposit with a new key.

## provider-unavailable

Status 503 with `Retry-After`. The card provider timed out, kept failing, the circuit breaker is open, or it answered with a status that isn't a decline, such as 401, 403, 404, 409 or 422. Those come from a wrong URL or key, or from a charge that already exists for this deposit, so they are treated like an outage. The deposit stays Pending and no money moved. This response isn't stored. Retry with the same Idempotency-Key: the API asks the provider again for the same deposit with the same provider key, so the card can't be charged twice. A deposit older than 5 minutes is left to the recovery worker, so a retry then returns its current state without asking the provider.

The Admin provider report (`GET /api/v1/reconciliation/provider`) answers 503 with this type too, without `Retry-After`, when the provider doesn't answer its listing or a lookup. It reports nothing then, because it can't tell a missing charge from an unknown one. Try again later.

## database-unavailable

Status 503 with `Retry-After`. The database couldn't be reached, or it was still resuming when the API's own retries ran out. This response isn't stored, and the client can't tell whether a commit went through. Retry with the same Idempotency-Key: the API either runs the request once or returns the response it stored. When the detail says the month's free allowance is used up, retrying doesn't help until the 1st of the next month.
