# 0007: Webhook signing

## Status

Accepted

## Context

The card provider tells us a charge succeeded or failed by calling `POST /api/v1/webhooks/provider`. That endpoint credits accounts, so anyone who can post a forged event there can create money. There's no user behind the call, so JWT auth doesn't fit. I looked at four options: an HMAC over the body only, an HMAC over a timestamp plus the body, mTLS or an IP allowlist, and asymmetric signatures where the provider signs with a private key.

## Decision

The provider sends `Webhook-Timestamp` (unix seconds) and `Webhook-Signature: v1=<hex>`, the HMAC-SHA256 of `"{timestamp}.{raw body}"`. The key is the UTF-8 bytes of a shared secret of at least 32 characters, set by `PROVIDER_WEBHOOK_SECRET` for both the API and FakeProvider. The API reads the raw bytes (64 KB at most), checks that the timestamp is within 5 minutes of `TimeProvider` in either direction, and compares with `CryptographicOperations.FixedTimeEquals` before it parses any JSON. Any failure gets a 401 with no detail, and the reason goes to the log. Each event id is stored in `ProcessedWebhookEvents` in the same transaction as the deposit change, so a captured request replayed inside the 5 minutes is a 200 that does nothing.

HMAC over the body only lost because a captured request would stay valid forever. mTLS and IP allowlists need extra infrastructure in Azure Container Apps, and the fake provider has no fixed IP. Asymmetric signatures would keep the signing key off our side, but with one sender and one receiver they add key distribution for no real gain.

## Consequences

- The signed bytes are exactly the bytes sent. FakeProvider serializes the payload once and sends that array, and the API checks the bytes it received, never a re-serialized copy.
- One secret and no rotation yet. The `v1=` prefix leaves room for a second scheme, or two keys during a rotation.
- If the provider's clock and ours drift more than 5 minutes apart, every webhook is rejected. The provider retries, so deliveries recover once the clocks agree.
