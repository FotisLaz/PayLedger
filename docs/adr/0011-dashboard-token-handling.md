# 0011: How the dashboard holds the user's token

## Status

Accepted. Amended by 0019.

## Context

The Blazor dashboard calls the API with the user's JWT. The token lasts 1 hour and can't be revoked, so anyone who copies it can move that user's money until it expires. It must never reach browser JavaScript, browser storage or a log line. Most pages are Interactive Server, so the token also has to reach a circuit, where there is no HttpContext. I looked at three options: the token in browser storage, the token inside the encrypted auth cookie (`SaveTokens`), and a server-side session store.

## Decision

A server-side session store. Login is a static SSR form with antiforgery that posts to the Web app, and the Web app calls `POST /api/v1/auth/token`. It signs the user in with a cookie (HttpOnly, Secure, SameSite=Strict, 1 hour like the token, no sliding) through a custom `ITicketStore`. The ticket, token included, stays in server memory. The cookie only carries the encrypted session id. The role comes from the token's payload without checking the signature, because the API checks it on every call anyway.

A circuit gets the user that ASP.NET Core captured when the circuit started, and that user has a random `sid` claim. On each call the typed client reads `sid` from `AuthenticationStateProvider`, looks up the token and sets `Authorization`. It's not a DelegatingHandler, because IHttpClientFactory builds handlers in its own DI scope, which doesn't see the circuit's user. The lookup costs a dictionary read per call, but signing out or expiry takes effect in open circuits at once. Copying the token into the circuit at start would keep a revoked session working until the tab closed.

Browser storage lost because any XSS could read the token. `SaveTokens` lost because the token would leave the server and ride, encrypted, on every request, and signing out couldn't revoke a copied cookie.

## Consequences

- An API 401 or an expired session ends the session and sends the user to `/login?expired=true`. HttpClient header logging is redacted, so the token never reaches a log.
- Sessions live in memory and the Data Protection key ring stays inside the container, on purpose. A restart signs everyone out, and an open login form fails antiforgery once. More than one replica (Step 10) needs session affinity, a shared key ring and a shared session store, or the app stays at one replica.
- Every login now comes from the Web app's IP, so the API's limit of 10 logins a minute is shared by all dashboard users. That's fine for three demo users and caps password spraying, but one person can block logins for a minute. Forwarded headers don't help locally, because Docker Desktop NATs every browser to one IP. I'll revisit it behind the Container Apps ingress in Step 10.
