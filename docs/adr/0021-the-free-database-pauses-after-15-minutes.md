# 0021: The free database pauses after 15 minutes

## Status

Accepted

## Context

ADR 0020 expected the free database to pause after 60 idle minutes, because Azure refused 15 and its list gives 60 as the default. After the deploy, `az sql db show` does report `autoPauseDelay: 60`. But the database paused 15.2, 15.7 and 15.9 minutes after the API stopped, on 13, 14 and 19 December. The times are in `docs/deploy.md`.

Microsoft's [free offer page](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier?view=azuresql) says the same: "The free tier databases automatically pause after 15 minutes of inactivity. The auto-pause delay is fixed and can't be changed". So the 60 that Azure reports isn't the delay the database uses.

## Decision

I plan with what the database does: 15 minutes. The cost of a wake-up comes from a measured one, not from a formula over a reported delay. Bicep doesn't change, because the delay still can't be set (ADR 0020). There is no other option: setting 15 fails, and setting 60 changes nothing.

## Consequences

- The idle clock starts when the API stops, not at the last request: the API's connection pool keeps its sessions open while the replica runs. The API stopped 7.3, 7.6 and 7.6 minutes after its last request.
- A short visit on 19 December (one sign-in) was billed for 26 minutes: 1,014 vCore seconds, about 41 a minute, or 0.68 vCore. Roughly, a wake-up costs (minutes of use + 7.5 + 15.5) x 60 x 0.68.
- That's about 100 short visits in the free 100,000 vCore seconds a month, not the 38 that ADR 0020 expected. After a week of deploys and checks, 95,733 were left. The first sign-in after a pause waits for the database; that is ADR 0022.
