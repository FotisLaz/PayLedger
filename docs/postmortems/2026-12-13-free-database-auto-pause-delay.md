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

I haven't seen the real delay yet, because the database doesn't exist. Two sources say the default is 60 minutes: the [serverless page](https://learn.microsoft.com/en-us/azure/azure-sql/database/serverless-tier-overview), and Azure's own list for the region. I read it on 13 December with `az sql db list-editions --location swedencentral --edition GeneralPurpose --service-objective GP_S_Gen5_1`:

```json
"supportedAutoPauseDelay": { "default": 60, "minValue": 15, "maxValue": 10080, "stepSize": 1, "unit": "Minutes", "doNotPauseValue": -1 }
```

The list allows 15, so it doesn't show the free offer's stricter rule either.

## Fix

The line is gone, so Azure picks the default. `useFreeLimit: true` and `freeLimitExhaustionBehavior: 'AutoPause'` stay.

I also compared every other property with the sample. `minCapacity: 0.5` and `zoneRedundant: false` aren't in it and only repeated defaults, so they're gone too. One difference is left: 1 vCore instead of the sample's 2. ADR 0020 has the comparison, the reason, and the new numbers for what a wake-up costs.

Only the next deploy can prove it, because build, lint and what-if passed with the mistake in the file too.

## Prevention

- `platform.bicep` sets only properties that Microsoft's sample for the free offer sets, and a comment says why.
- A clean what-if isn't proof that a deploy works. It shows what would change, and here it didn't show that Azure would refuse a value.
- The real delay gets read from the database after the deploy and goes into `docs/deploy.md`, instead of being taken from a page.
