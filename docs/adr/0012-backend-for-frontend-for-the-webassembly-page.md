# 0012: Backend-for-frontend for the WebAssembly page

## Status

Accepted

## Context

The account page (history with keyset paging) is now InteractiveAuto. `blazor.web.js` picks the mode when the page's component starts (`getAutoRenderMode` in .NET 10). It uses WebAssembly if WebAssembly components are already on the page, and Server if Server components are. Otherwise it uses WebAssembly when the runtime has loaded or its resource hash in localStorage says it's cached, and Server while the runtime downloads in the background. Every other interactive page in this dashboard is Server, so the account page runs in WebAssembly only on a full load (reload, new tab, typed URL) once the runtime is cached. Reached from My accounts, it runs on Server. In WebAssembly it runs in the browser, where the session store that holds the API token (ADR 0011) is out of reach. The page still has to read the account and its history. I looked at three options: give the browser the token, have the browser call the API with the session cookie, or put a backend-for-frontend (BFF) in the Web app.

## Decision

A BFF. The Web app has two GET endpoints, `/bff/accounts/{id}` and `/bff/accounts/{id}/history`. They take the session cookie, look up the token in the same session store and call the API through the same typed client as the Server pages. They return only the DTO or a ProblemDetails with a traceId, always with `Cache-Control: no-store`. A call without a valid session gets 401, not a redirect, and an API 401 ends the session first. The page reads through one `IHistoryClient`: on the server it calls the API directly, never its own BFF, and in WebAssembly it calls the BFF. Only the name and role claims are serialized to WebAssembly. The session id stays on the server.

The token in the browser lost because any XSS could copy it and move that user's money from anywhere for an hour. The BFF doesn't stop XSS: a script on the page can still call `/bff` with the cookie while the page is open. But it can't take the token away to use from another machine or after the tab closes, and the BFF only reads, so it can't move money. Calling the API with the cookie lost because the API would need cookie auth, antiforgery and CORS for the dashboard's origin next to its bearer auth.

The BFF has no antiforgery token or custom header. Both endpoints are GET reads, the cookie is SameSite=Strict and there is no CORS, so another site can't send the cookie or read the answer. A POST on the BFF would need antiforgery first.

## Consequences

- WebAssembly costs a download. On the first WebAssembly visit the browser fetches 52 files, 2,283 KB as served (51 files brotli, 1 gzip), plus one ICU file picked by the browser's language: 141 KB for English, 243 KB at most. Measured with curl against the compose image. After that the browser keeps it: on a second full load in Brave every `_framework` file came from memory or disk cache, with 0.0 kB transferred. The browser asks for them by fingerprinted names, which are served with `Cache-Control: max-age=31536000, immutable`.
- If the `.wasm` files fail to load after an earlier successful load, the page doesn't fall back to Server. It's a known gap in the failure modes.
- Every call in WebAssembly takes an extra hop through the Web app. Over 200 calls each after 20 warm-up calls, a history page took p50 5.4 ms and p95 6.2 ms through the BFF, against p50 4.3 ms and p95 5.1 ms from the API directly. That was all on localhost, so it hides network cost. With the Web app and the API in different places, the hop would cost more.
- A page in WebAssembly doesn't recheck its session every minute like a Server page does. It finds out on its next call.
- The BFF uses the in-memory session store, so ADR 0011's limit of one replica still applies.
