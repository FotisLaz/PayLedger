# Problem types

The API returns errors as ProblemDetails (RFC 9457). These are the `type` values specific to PayLedger. Other errors use the standard type for their status code.

## insufficient-funds

Status 422. The transfer would take the source account below its overdraft limit, which is 0 unless the account has one. No money moved. The response is stored under the Idempotency-Key, so a retry with the same key gets the same 422. Add funds, then send the transfer with a new key.

## currency-mismatch

Status 422. The request's currency isn't the currency of the source or destination account, or the two accounts use different currencies. There is no FX. No money moved, and the response is stored under the key like the one above.

## idempotency-key-reuse

Status 422. This user already sent a different request with the same Idempotency-Key. The first request isn't affected. Use a new key for a new request. This response isn't stored.

## deposit-rejected

Status 422. The card provider gave a final no to the charge, meaning a 4xx other than 408 or 429. The deposit is Failed and no money moved. The response is stored under the Idempotency-Key, so a retry with the same key gets the same 422. Send a new deposit with a new key.

## provider-unavailable

Status 503 with `Retry-After`. The card provider timed out, kept failing, or the circuit breaker is open. The deposit stays Pending and no money moved. This response isn't stored. Retry with the same Idempotency-Key: the API asks the provider again for the same deposit with the same provider key, so the card can't be charged twice. A deposit older than 5 minutes is left to the recovery worker, so a retry then returns its current state without asking the provider.

The Admin provider report (`GET /api/v1/reconciliation/provider`) answers 503 with this type too, without `Retry-After`, when the provider doesn't answer its listing or a lookup. It reports nothing then, because it can't tell a missing charge from an unknown one. Try again later.
