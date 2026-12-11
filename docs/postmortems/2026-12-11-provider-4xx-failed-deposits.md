# Any provider 4xx failed the deposit for good

## What happened

This never failed for anyone. An external review of main asked which statuses on `POST /charges` mark a deposit Failed. Since Step 5, every 4xx except 408 and 429 did. So a `Provider:BaseUrl` like `https://provider/v1`, without its trailing slash, would have sent every POST to `https://provider/charges`, got 404, and failed every deposit with 422 `deposit-rejected`. That 422 was stored under the Idempotency-Key, so after the URL was fixed, a retry with the same key still got the 422. A gateway answering 401 or 403 for a wrong key would have done the same. I reproduced it on main with a new test: 401, 403, 404, 409 and 422 all came back as 422 with a Failed deposit.

## Root cause

`ProviderClient.CreateChargeAsync` listed what was not final (2xx, 408, 429, 5xx) and treated everything else as the provider saying no. Most 4xx answers say nothing about the charge, though. Two of them even mean a charge may exist: a 409 for a request with the same key still in flight, and FakeProvider's 422 for a reference it already charged with other values. The lookup in the same class already treated a 404 as "wrong URL, unavailable". The POST had the opposite rule.

## Fix

The rule is now an allowlist: only a 400 is a decline. FakeProvider answers it before it makes a charge. Any other status is unavailable. The deposit stays Pending with no charge id, the claim is released, nothing is stored under the key, an error is logged with the status, and the API answers 503. The recovery worker settles the deposit later, as it does after an outage.

## Prevention

- `Provider_answer_that_is_not_a_decline_leaves_the_deposit_pending_and_returns_503` covers 401, 403, 404, 409 and 422, and checks that a same-key retry calls the provider again.
- Startup fails unless `Provider:BaseUrl` ends with "/", so the slash that caused the 404 in the first place can't be missed. `ProviderOptionsTests` covers it.
- The trade-off: a real provider that declines on the POST with, say, 402 now gets a 503 first and reaches Failed later through the worker. That's a slower answer, but never a wrong one.
