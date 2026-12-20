# The Azure deployment

What I record while PayLedger runs on Azure. It runs for a limited time on a free account, and GitHub deletes old run logs, so the output is copied here. ADRs 0015 to 0022 explain the design. I filled the sections in from the run logs, Log Analytics and Application Insights, without addresses or ids.

## When

| | |
|---|---|
| First deploy | 13 December 2026 |
| Teardown | before 11 January 2027, filled in just before it |
| Region | `swedencentral` |

My free subscription can't create a serverless General Purpose database in `northeurope`, `westeurope` or `germanywestcentral`: "Provisioning is restricted in this region". The free offer needs that tier. `swedencentral` has it, with the same `AutoPause` behaviour at the free limit. `bootstrap.sh` found this in its SQL check, before it created anything. Its default is still `northeurope`, so every run needs the region: `infra/bootstrap.sh <alert-email> swedencentral`.

The estimate below doesn't change. On 12 December 2026 the list prices for Container Apps were the same in `northeurope` and `swedencentral`. Log Analytics costs more there, 2.73 instead of 2.52 EUR per GB, but only after the first 5 GB a month, and the daily cap keeps it under that.

## First deploy

The first try, Deploy run 49129055853 on 13 December, failed in "Deploy the platform" after 947 seconds: the free database only accepts the default auto pause delay (ADR 0020). On the same run, the first push of two of the three new packages was refused with `denied`, and a rerun of the job pushed them.

The first green deploy was commit 7ebfd9d, CI run 49139987566, Deploy run 49140576838, on 13 December. How long each step took, in seconds:

| Preview platform | Deploy platform | Migrate | Preview apps | Deploy apps | API smoke | Dashboard smoke | Runtime check |
|---|---|---|---|---|---|---|---|
| 26 | 97 | 59 | 21 | 36 | 49 (the script itself 15) | 17 | 8 |

I deleted the logs of both runs, because the second deploy's preview showed the internal host names (fixed in #26). The numbers above are from my notes. The latest deploy, for #27, was commit 7767f4d, CI run 50514320756 and Deploy run 50514985381, all green.

## Smoke output

From Deploy run 50514985381 (19 December), without addresses or ids. The API job:

```
OK   /health/ready is 200 after 1 s
OK   token for the smoke user
     deposit attempt 1 is Succeeded null
OK   deposit charged by the provider and credited by its webhook
OK   transfer, and its replay with the same key returns the same response
OK   the same key with another body is refused
OK   balances moved by exactly one deposit and one transfer
OK   reconciliation is balanced
The API smoke run passed in 14 s
```

The dashboard check:

```
OK   /health/live is 200 after 0 s
200 /login -> Components/Layout/ReconnectModal.cyz5k529gx.razor.js
200 /login -> PayLedger.Web.qzsirc9s74.styles.css
200 /login -> _content/MudBlazor/MudBlazor.min.002nf0s2a2.css
200 /login -> _content/MudBlazor/MudBlazor.min.d0dwz48d8r.js
200 /login -> _framework/blazor.web.69gtqladhm.js
200 /login -> app.vxdvvpz5yi.css
200 text/javascript ghcr.io/fotislaz/payledger-web:7767f4d8815891050640abdb135758b136ec08c9 -> _framework/dotnet.js
```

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
| 3 | 20 December, after the fix | after 36.7 s | after 48.2 s | 76.9 s, one press. The page showed the slow sign-in note |

In runs 1 and 2 one connection failed with -2 after the 30 second connect timeout, and no 40613 arrived. Run 2's token request waited 47.6 seconds behind other connections in SqlClient's pool. The postmortem of 19 December has the details.

Run 3 had the 100 second connect timeout and no -2. The token request waited 35.8 seconds inside one connection open and then signed in. With the old 30 seconds it would have had to connect by about 12:45:47, and the first query only worked at 12:45:52.75, so I think it would have got a 503. That's an inference from the times, I didn't run it.

Run 3 also had the first 40613 I've seen on Azure, in the outbox, 4 seconds after Azure reported the resume. It came during the login, and EF retried it after 5 seconds, as ADR 0018 expects. The outbox doesn't trace its own queries, so the log doesn't show how the retry went.

The API took 36.6 seconds from the dashboard's call to the request arriving, more than the 32 seconds ADR 0022 used. 36.6 plus 100 is still inside the 3 minute login, and `AzureTimeoutTests` now uses 37.

The database paused 15.2, 15.7 and 15.9 minutes after the API stopped (13 December 18:42:34 to 18:57:47, 14 December 18:58:06 to 19:13:46, 19 December 15:52:14 to 16:08:10). The API stopped 7.3, 7.6 and 7.6 minutes after its last request. One short visit was billed 1,014 vCore seconds (ADR 0021).

## Cold starts

Seconds from the scale signal to "Now listening" and to the first request the app served, from zero replicas.

| Run | Web | API | FakeProvider |
|---|---|---|---|
| 1, 14 December | 22.7 / 36.3 | 18.9 / 31.5 | 14.9 (container started) / 26.8 |
| 2, 19 December | first page after 29 | 14.6 / 27.9 | |
| 3, 20 December | 19.1 / 31.9, from the replica being scheduled | 23.8 / 36.6 | |

On 14 December a webhook to the sleeping FakeProvider timed out twice, 10 seconds each, and went through on attempt 3, 46.5 seconds after the first. The outbox's retries cover a cold subscriber.

## Things only Azure could answer

- What are the database's real `autoPauseDelay` and `minCapacity`? Azure reports 60 minutes and 0.5 vCore, `useFreeLimit` true and `AutoPause` (13 December). But the database pauses after about 15 minutes, as Microsoft's free offer page says (ADR 0021).

  ```sh
  SQL=$(az sql server list -g payledger --query "[0].name" -o tsv | tr -d '\r')
  az sql db show -g payledger -s $SQL -n payledger --query "{delay:autoPauseDelay, minCapacity:minCapacity, freeLimit:useFreeLimit, atLimit:freeLimitExhaustionBehavior}" -o table
  ```

- Do all apps reach zero, and does SQL pause? Yes. Before both measurements, all three apps had 0 replicas (`ScaledToZero`) and the database was `Paused`.
- Does an open dashboard tab keep the Web app awake? Not tested.
- Which addresses does the ingress call from? They aren't in any log, because the apps don't record client addresses. The proxy check above shows that the trusted network is right.
- Which signals reach Application Insights? Requests, dependencies (HTTP, SQL and our own spans), logs and exceptions, from all three apps. No metrics: the environment's agent doesn't take them (`infra/platform.bicep`).
- Does the stop operation in the runbook ("Stop everything") take every app to zero replicas, and does start bring it back? Not tested.
- Why did the API call its local identity endpoint for 5.4 seconds just before the first queries went through in run 3 (12:45:46.4 to 12:45:51.8)? I don't know yet, or whether it adds to every resume.
- What happens to a login cookie from before the Web app restarted? Its first `GET /login` logged "An exception was thrown while deserializing the token", because the old antiforgery cookie was made with keys that only lived in the stopped container. The page worked, and so did the sign-in after it.

## Cost

The estimate is 0.00 to 0.03 EUR a month. On 20 December at 12:45 UTC the database's `free_amount_remaining` was 94,335 of 100,000 vCore seconds, so 5,665 were used since it was created on 13 December. The final number from the portal comes in a commit just before the teardown.

## Screenshots

They go in the README in Step 11.
