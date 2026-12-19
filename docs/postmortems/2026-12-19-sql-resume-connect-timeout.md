# The first sign-in after a pause nearly timed out

## What happened

I timed the first sign-in after the free database had paused, on 14 and 19 December. Both worked, in 30.6 and 80.2 seconds on the server. The logs showed how close it was.

On 14 December the database answered its first query about 61 seconds after the API first tried to connect. The token request had started its own connection later, and got the database after 27.7 of its 30 seconds. On 19 December the token request waited 47.6 seconds, with no error and no retry in the log. Both times the outbox worker's connection failed with SQL error -2 after exactly 30 seconds. A resume a few seconds slower would have turned the sign-in into a 503.

## Root cause

ADR 0018 assumed that a paused database refuses logins with 40613 and that EF Core retries that for about 86 seconds. Neither happened. No 40613 reached the API, and SqlClient waited inside one open until its `Connect Timeout` of 30 seconds ran out, then threw -2, which EF doesn't retry.

The 47.6 seconds came from SqlClient's pool. It opens one connection at a time: the token request waited behind the outbox and the deposit worker, then got a fresh 30 seconds of its own.

My tests used 40613 from an interceptor, so they showed the retries that ADR 0018 described, not what Azure does.

## Fix

`Connect Timeout` is 100 seconds in both Azure connection strings, and the dashboard's login waits 3 minutes instead of 2 (ADR 0022). The login page says the first sign-in can take that long, so nobody reloads in the middle of it.

## Prevention

- A new test opens a connection through a port that refuses connections for 5 seconds, so SqlClient's own waiting is tested and not only EF's.
- `AzureTimeoutTests` checks the Bicep timeouts against the measured resume.
- A third measurement after this deploy should show the token request without a -2.
