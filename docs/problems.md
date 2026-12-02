# Problem types

The API returns errors as ProblemDetails (RFC 9457). These are the `type` values specific to PayLedger. Other errors use the standard type for their status code.

## insufficient-funds

Status 422. The transfer would take the source account below its overdraft limit, which is 0 unless the account has one. No money moved. The response is stored under the Idempotency-Key, so a retry with the same key gets the same 422. Add funds, then send the transfer with a new key.

## currency-mismatch

Status 422. The request's currency isn't the currency of the source or destination account, or the two accounts use different currencies. There is no FX. No money moved, and the response is stored under the key like the one above.

## idempotency-key-reuse

Status 422. This user already sent a different request with the same Idempotency-Key. The first request isn't affected. Use a new key for a new request. This response isn't stored.
