# 0022: Waiting for a resuming database

## Status

Accepted

## Context

ADR 0018 expected a paused database to refuse logins with error 40613, and EF Core to retry that for about 86 seconds. On Azure no 40613 ever arrived. Instead SqlClient waited for its whole `Connect Timeout` (it was 30 seconds) and threw -2, a client timeout. So it looks like Azure holds the login while the database resumes; I can only see the timing, not the gateway. EF doesn't retry -2, because a command timeout can come after a commit. Twice, the first query worked about 61 seconds after the first try. The sign-ins only worked because their own connection started later; the postmortem of 19 December has the details.

## Decision

In Azure, `Connect Timeout` is 100 seconds, set once in `infra/names.bicep` for the API and the migrate job. That's more than 1.5 x 61 seconds, the margin ADR 0018 asks for. The dashboard's login waits 3 minutes: the API took up to 32 seconds to start, then up to 100 for a connection, and the ingress cuts a request at 240.

Retrying -2 in our own strategy lost: it can't tell an open from a command except by the message text. A higher `ConnectRetryCount` lost: it only repeats errors that arrive, inside the same timeout. Retrying in the Web app lost: each try starts the wait again and spends one of the 10 sign-ins a minute.

## Consequences

- A database that is really down gets a 503 after up to 100 seconds instead of 30. Errors the server sends still come at once: in a test, a login error came back after 0.0 seconds, so I expect a used-up allowance (42119) to get its 503 right away; I couldn't trigger 42119.
- Signed-in pages keep their 15 seconds. After a pause the first click says the API isn't answering, and a later one works (`docs/failure-modes.md`).
- Compose and the tests keep the defaults. `AzureTimeoutTests` checks the Bicep numbers against the measured ones.
- ADR 0018's retries still cover what EF does see: dropped connections, deadlocks, and 40613 if it ever comes.
