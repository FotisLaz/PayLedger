# The Azure deployment

What I record while PayLedger runs on Azure. It runs for a limited time on a free account, and GitHub deletes old run logs, so the output is copied here. ADRs 0015 to 0020 explain the design. The sections are empty until the first deploy and get filled in before the teardown.

## When

| | |
|---|---|
| First deploy | not yet |
| Teardown | not yet |
| Region | `swedencentral` |

My free subscription can't create a serverless General Purpose database in `northeurope`, `westeurope` or `germanywestcentral`: "Provisioning is restricted in this region". The free offer needs that tier. `swedencentral` has it, with the same `AutoPause` behaviour at the free limit. `bootstrap.sh` found this in its SQL check, before it created anything. Its default is still `northeurope`, so every run needs the region: `infra/bootstrap.sh <alert-email> swedencentral`.

The estimate below doesn't change. On 12 December 2026 the list prices for Container Apps were the same in `northeurope` and `swedencentral`. Log Analytics costs more there, 2.73 instead of 2.52 EUR per GB, but only after the first 5 GB a month, and the daily cap keeps it under that.

## First deploy

The commit, the CI and deploy run ids, and how long each step took.

## Smoke output

From the API job and the dashboard check, without addresses or ids.

## Does the API see the browser's address?

`trustedProxyNetwork` in `infra/apps.bicep` is an assumption (ADR 0019). After the first deploy:

1. Sign in to the dashboard, wait a few minutes for the logs, and run this. It has to find nothing. A line names the address that is missing from the network.

   ```kusto
   ContainerAppConsoleLogs
   | where ContainerAppName in ('payledger-api', 'payledger-web') and Log has 'Unknown proxy'
   | project TimeGenerated, ContainerAppName, Log
   ```

2. No line also happens when the header never arrives, so test the limit itself. Enter a wrong password 11 times within a minute, until the dashboard says there were too many attempts. In the same minute, sign in from a phone on mobile data. That has to work, because it's another address.

| Check | Result |
|---|---|
| No "Unknown proxy" line | not yet |
| The phone can sign in while the laptop is limited | not yet |

## Azure SQL resume time

Three measurements: let the database pause, sign in, and time it. The API's retries have to cover at least 1.5 times the slowest (ADR 0018).

| Run | Resume | Sign-in in total |
|---|---|---|
| 1 | | |
| 2 | | |
| 3 | | |

## Cold starts

Time to the first answer from zero replicas, for the Web app and for an internal call that wakes the API or the FakeProvider.

## Things only Azure could answer

- What are the database's real `autoPauseDelay` and `minCapacity`? I expect 60 minutes and 0.5 vCore, and ADR 0020 has what a wake-up costs then. Not read yet.

  ```sh
  SQL=$(az sql server list -g payledger --query "[0].name" -o tsv | tr -d '\r')
  az sql db show -g payledger -s $SQL -n payledger --query "{delay:autoPauseDelay, minCapacity:minCapacity, freeLimit:useFreeLimit, atLimit:freeLimitExhaustionBehavior}" -o table
  ```

- Do all apps reach zero, and does SQL pause?
- Does an open dashboard tab keep the Web app awake?
- Which addresses does the ingress call from?
- Which signals reach Application Insights?
- Does the stop operation in the runbook ("Stop everything") take every app to zero replicas, and does start bring it back?

## Cost

What the portal shows at the end, next to the estimate of 0.00 to 0.03 EUR a month.

## Screenshots

The dashboard, a trace in Application Insights, the resource group, and a green deploy run.
