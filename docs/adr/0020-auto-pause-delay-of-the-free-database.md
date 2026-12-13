# 0020: The auto-pause delay of the free database

## Status

Accepted

## Context

ADR 0016 assumes that Azure SQL pauses after 15 idle minutes, and the Bicep file set `autoPauseDelay: 15`. The first deploy failed on that line: "Only default value for auto pause delay is allowed for Free Limit database with auto pause exhaustion behavior".

Microsoft's pages don't settle what the default is. The [free offer page](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-offer) says free databases pause after 15 minutes and the delay can't be changed. The [serverless page](https://learn.microsoft.com/en-us/azure/azure-sql/database/serverless-tier-overview) gives 60 minutes as the default for General Purpose. Azure refused 15, so I expect 60.

## Decision

The Bicep file doesn't set the delay, and Azure uses its default for the free offer. `useFreeLimit` and `AutoPause` stay explicit, because they are what keeps the database free.

Setting 60 lost: it's a guess, and it would fail the same way if the default is something else. `BillOverUsage` lost because the database could then cost money. A paid serverless database, where I could choose 15, lost for the same reason.

## Consequences

- One wake-up costs (5 + delay) minutes x 60 x 0.675 vCore. The 5 minutes are the time until the API stops, and 0.675 is the least SQL bills while it's online (0.67 in ADR 0016).

  | Delay | vCore seconds per wake-up | Wake-ups in the free 100,000 a month |
  |---|---|---|
  | 15 minutes (ADR 0016) | (5 + 15) x 60 x 0.675 = 810 | about 120 |
  | 60 minutes (expected) | (5 + 60) x 60 x 0.675 = 2,632.5, about 2,630 | about 38 |

- With 60 minutes that's a little more than one visit a day, if each one finds the database paused. Visits close together share a wake-up. When the allowance is used up, the database pauses until the 1st. It still can't cost anything.
- An API that never sleeps uses up the month in under two days, as before. The delay doesn't matter then.
- I read the real delay from the database after the deploy, and it goes into `docs/deploy.md`. If it isn't 60, the same formula gives the right numbers.
