# The first Azure deploy failed at the database

## What happened

The first deploy to Azure (run 49129055853, attempt 3, commit `4a4f33e`) failed at "Deploy the platform" after 947 seconds. Azure refused the database:

> ProvisioningDisabled: Only default value for auto pause delay is allowed for Free Limit database with auto pause exhaustion behavior

Azure refused it 17 seconds into that operation. The step ended much later because the Container Apps environment in the same deployment took 15 minutes.

The rest of the platform was created and stayed: Log Analytics, Application Insights, the environment, the SQL server with its firewall rule, and the two jobs. The migration, the apps and the smoke runs were skipped. There was no data yet, so nothing was lost.

## Root cause

`infra/platform.bicep` set `autoPauseDelay: 15`. A free database that pauses at its limit accepts only the default there, and 15 was refused.

Microsoft's [free offer page](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-offer) says these databases pause after 15 minutes and the delay can't be changed. So the value matched the page, and Azure still refused it. The template samples on the same page don't set the delay at all.

Nothing before the deploy caught it:

- The Bicep build and lint passed.
- `infra/what-if.sh` and the preview step in the deploy both listed the database as a resource to create, without an error.

I don't know the real default yet. The [serverless page](https://learn.microsoft.com/en-us/azure/azure-sql/database/serverless-tier-overview) says 60 minutes for General Purpose.

## Fix

The line is gone, so Azure picks the default. `useFreeLimit: true` and `freeLimitExhaustionBehavior: 'AutoPause'` stay. ADR 0020 has the new numbers for what a wake-up costs.

Only the next deploy can prove it, because build, lint and what-if passed with the mistake in the file too.

## Prevention

- A comment in `platform.bicep` says why the delay isn't set.
- A clean what-if isn't proof that a deploy works. It shows what would change, and here it didn't show that Azure would refuse a value.
- The real delay gets read from the database after the deploy and goes into `docs/deploy.md`, instead of being taken from a page.
