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

2. No line also happens when the header never arrives, so test the limit itself. Enter a wrong password 11 times within a minute, until the dashboard says there were too many attempts. In the same minute, sign in from a second address. That has to work. Open the second login form before you start, because the limit lasts only until the minute is over. A phone on the laptop's hotspot doesn't count: it has the laptop's public address.

| Check | Result (14 December) |
|---|---|
| No "Unknown proxy" line | None in the API or the Web app since the first deploy. Both log that line at Debug, so it would show. |
| A second address can sign in while the laptop is limited | Yes. A Tor Browser window got "Invalid user name or password" 5.5 seconds after the laptop's 429, with about 28 seconds of the laptop's minute left. |
| Same address, same limit (control) | Yes. A phone on the laptop's hotspot got the 429 too, 11.5 seconds after the laptop. |

An earlier try with the phone came 98 seconds after the laptop's minute had ended, so it showed nothing. The addresses themselves aren't in any log.

## Azure SQL resume time

Let the database pause, sign in once, and time it. The connect timeout has to cover at least 1.5 times the slowest (ADR 0022). Resume counts from the API's first connection attempt.

| Run | Day | Azure says resumed | First query | Sign-in on the server |
|---|---|---|---|---|
| 1 | 14 December | after 42 s | after 61 s | 30.6 s, but I had reloaded during the wait: 84.4 s from the first press |
| 2 | 19 December | after 46.5 s | after 60.6 s | 80.2 s, one press |
| 3 | after this fix | | | |

Both times one connection failed with -2 after the 30 second connect timeout, and no 40613 arrived. Run 2's token request waited 47.6 seconds behind other connections in SqlClient's pool. The postmortem of 19 December has the details.

The database paused 15.2, 15.7 and 15.9 minutes after the API stopped (13 December 18:42:34 to 18:57:47, 14 December 18:58:06 to 19:13:46, 19 December 15:52:14 to 16:08:10). The API stopped 7.3, 7.6 and 7.6 minutes after its last request. One short visit was billed 1,014 vCore seconds (ADR 0021).

## Cold starts

Time to the first answer from zero replicas, for the Web app and for an internal call that wakes the API or the FakeProvider.

## Things only Azure could answer

- What are the database's real `autoPauseDelay` and `minCapacity`? Azure reports 60 minutes and 0.5 vCore, `useFreeLimit` true and `AutoPause` (13 December). But the database pauses after about 15 minutes, as Microsoft's free offer page says (ADR 0021).

  ```sh
  SQL=$(az sql server list -g payledger --query "[0].name" -o tsv | tr -d '\r')
  az sql db show -g payledger -s $SQL -n payledger --query "{delay:autoPauseDelay, minCapacity:minCapacity, freeLimit:useFreeLimit, atLimit:freeLimitExhaustionBehavior}" -o table
  ```

- Do all apps reach zero, and does SQL pause? Yes. Before both measurements, all three apps had 0 replicas (`ScaledToZero`) and the database was `Paused`.
- Does an open dashboard tab keep the Web app awake?
- Which addresses does the ingress call from? They aren't in any log, because the apps don't record client addresses. The proxy check above shows that the trusted network is right.
- Which signals reach Application Insights? Requests, dependencies (HTTP, SQL and our own spans), logs and exceptions, from all three apps. No metrics: the environment's agent doesn't take them (`infra/platform.bicep`).
- Does the stop operation in the runbook ("Stop everything") take every app to zero replicas, and does start bring it back?

## Cost

What the portal shows at the end, next to the estimate of 0.00 to 0.03 EUR a month.

## Screenshots

The dashboard, a trace in Application Insights, the resource group, and a green deploy run.
