# 0002: Demo auth with self-issued JWTs

## Status

Accepted

## Context

The API needs to know who is calling so a customer only ever sees their own accounts, and an Admin can see everything for reconciliation. A real bank would get identities from an identity provider. I looked at three options: an external IdP (Entra ID or a Keycloak container), cookie auth with ASP.NET Core Identity, and the API issuing its own JWTs for a few seeded users.

## Decision

The API issues its own tokens. `POST /api/v1/auth/token` takes a user name and password for one of the seeded users (alice, bob, admin) and returns an HS256 JWT that lasts 1 hour, with only `sub` and `role` claims. Validation uses the standard JwtBearer handler with 30 seconds of clock skew. Expiry is checked against the injected `TimeProvider`, so tests can move the clock. Passwords are hashed with PBKDF2-SHA256 at 600,000 iterations, using `Rfc2898DeriveBytes` from the BCL.

An external IdP lost because it adds a container or a tenant, app registrations and redirect setup, all for a demo with three users. Cookie auth with Identity lost because the Blazor dashboard and k6 call the API over HTTP with a bearer token, and Identity brings a dozen tables I don't need. HS256 is fine while the API is the only issuer and the only validator. With an IdP it would be RS256 and a JWKS endpoint.

## Consequences

- This is for demo only. There is no refresh token, no lockout and no way to revoke a token before it expires.
- The signing key and the demo password come from user-secrets or env vars, never from appsettings. The app refuses to start with a key shorter than 32 bytes.
- Someone else's account returns 404 instead of 403, so account ids can't be probed.
- Swapping in a real IdP later only changes token validation settings. Controllers just read `sub` and `role`.
