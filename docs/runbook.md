# Runbook

For the Azure deployment. The commands are for Git Bash or Linux, signed in with `az login`. Set these first:

```sh
export MSYS_NO_PATHCONV=1
RG=payledger
VAULT=$(az keyvault list -g $RG --query "[0].name" -o tsv | tr -d '\r')
```

Run the queries in the portal: payledger-logs, Logs. Logs arrive a few minutes late.

## Find the dashboard

```sh
az containerapp show -g $RG -n payledger-web --query properties.configuration.ingress.fqdn -o tsv
```

Copy the demo password (alice, bob and admin) without printing it. Windows clipboard history can keep it, so clear that afterwards.

```sh
az keyvault secret show --vault-name $VAULT --name demo-password --query value -o tsv | tr -d '\r\n' | clip
```

## Alert: 5xx answers

**Means:** the API or the Web app answered at least one request with a 5xx in the last 5 minutes. Always on, free.

**Check:** what the API logged, newest first.

```kusto
ContainerAppConsoleLogs
| where ContainerAppName in ('payledger-api', 'payledger-web') and Log has_any ('"LogLevel":"Error"', '"LogLevel":"Critical"')
| project TimeGenerated, ContainerAppName, Log
| top 50 by TimeGenerated
```

**Do:**
- "The database was unavailable" with SQL error 40613: the database was resuming for longer than the API retries. If it happens again, measure the resume time and raise `Database__MaxRetryCount` (ADR 0018).
- SQL error 42119: the month's free allowance is used up. Nothing to do before the 1st. Look for what kept the API awake ("The budget email arrived").
- Anything else: the ProblemDetails `traceId` finds the request in Application Insights. If it started with a deploy, roll back.

## Alert: delivery dead-lettered

**Means:** a subscriber failed 10 times in a row and the API gave up on one event. It's on only when `alertsEnabled` is true. The alert covers 24 hours, so it resolves a day later, and more dead letters in that time don't send another email.

**Check:**

```kusto
ContainerAppConsoleLogs
| where ContainerAppName == 'payledger-api' and Log has 'is dead-lettered after'
| project TimeGenerated, Log
| top 20 by TimeGenerated
```

**Do:** the line has the subscription and the last error. 401 means the secrets differ: see "Subscriber secret" below. There is no replay endpoint, so a dead letter stays in the table.

## Alert: outbox backlog growing

**Means:** for 30 minutes there was always something waiting, and there is more now than at the start. Only with `alertsEnabled`.

**Check,** also by hand while the rule is off:

```kusto
ContainerAppConsoleLogs
| where ContainerAppName == 'payledger-api' and Log has 'Outbox backlog: '
| parse Log with * 'Outbox backlog: ' Messages: long ' messages and ' Deliveries: long ' deliveries pending' *
| project TimeGenerated, Messages, Deliveries
| top 60 by TimeGenerated
```

**Do:**
- Deliveries grow: the subscriber is down or slow. Look for "Delivery" warnings in the API's log.
- Messages grow: the dispatcher isn't running. Look for "Outbox dispatch failed", then restart the API.
- No new lines: the API is asleep. The backlog moves again when someone opens the dashboard.

## Alert: deposits overdue

**Means:** for 30 minutes at least one deposit was Pending for longer than 5 minutes. Only with `alertsEnabled`.

**Check,** also by hand while the rule is off:

```kusto
ContainerAppConsoleLogs
| where ContainerAppName == 'payledger-api' and Log has 'Overdue deposits: '
| parse Log with * 'Overdue deposits: ' Overdue: long ' still pending' *
| project TimeGenerated, Overdue
| top 60 by TimeGenerated
```

Then look for "has no record of accepted charge" in the same log. That line names the deposit.

**Do:**
- "No record of accepted charge": the FakeProvider stopped before it sent the webhook and forgot the charge. The deposit stays Pending until a person decides (failure modes).
- Otherwise the provider doesn't answer. Check that payledger-fakeprovider starts.

## The log alert rule

On, about 0.55 EUR a month: `gh variable set ALERTS_ENABLED --body true`, then run the deploy again for the current sha.

Off: `gh variable delete ALERTS_ENABLED`. A deploy doesn't delete the rule, so also run:

```sh
az resource delete -g $RG -n payledger-log-alerts --resource-type Microsoft.Insights/scheduledQueryRules
```

## The budget email arrived

The budget only sends email, about once a day. It stops nothing. An app that doesn't go to sleep is the likely reason.

1. See what runs now. An empty list means the app is at zero.

   ```sh
   for app in payledger-web payledger-api payledger-fakeprovider; do
     echo "$app:"; az containerapp replica list -g $RG -n $app --query "[].properties.createdTime" -o tsv
   done
   ```

2. See which one stayed awake in the last days. A healthy app has hours with 0.

   ```sh
   ID=$(az containerapp show -g $RG -n payledger-web --query id -o tsv | tr -d '\r')
   az monitor metrics list --resource $ID --metric Replicas --interval 1h --offset 3d --aggregation Maximum -o table
   ```

3. Stop it.

## Stop everything

`az containerapp` has no "stop", but [the API behind it does](https://learn.microsoft.com/en-us/rest/api/resource-manager/containerapps/container-apps/stop?view=rest-resource-manager-containerapps-2025-07-01). Stop the Web app first, so that nobody wakes the others.

```sh
for app in payledger-web payledger-api payledger-fakeprovider; do
  ID=$(az containerapp show -g $RG -n $app --query id -o tsv | tr -d '\r')
  az resource invoke-action --action stop --ids $ID --api-version 2025-07-01 --output none
  az containerapp replica list -g $RG -n $app --query "length(@)" -o tsv
done
```

The last number has to become 0 for each app. To start them again, run the same loop with `--action start`. Do that before the next deploy, because its smoke run needs all three.

I don't deactivate the revision instead: Microsoft describes that [for multiple revision mode](https://learn.microsoft.com/en-us/azure/container-apps/revisions#revision-modes), and these apps run in single revision mode.

## Roll back a deploy

```sh
gh workflow run deploy.yml -f sha=<previous sha>
```

A failed run prints this with the last sha that passed. It's also here: `az group show -n $RG --query tags.lastGoodSha -o tsv`. The images still exist, so nothing is built. Migrations aren't rolled back. The run waits for your approval like any other.

## Rotate a secret

A new version is 48 random bytes:

```sh
az keyvault secret set --vault-name $VAULT --name <name> --value "$(openssl rand -base64 48)" --output none
```

To restart an app so that it reads the new version:

```sh
REV=$(az containerapp revision list -g $RG -n <app> --query "[?properties.active].name | [0]" -o tsv | tr -d '\r')
az containerapp revision restart -g $RG -n <app> --revision $REV
```

| Secret | Steps | Effect |
|---|---|---|
| `jwt-signing-key` | New version, restart payledger-api | Everyone signs in again |
| `provider-webhook-secret` | Wait until no deposit is Pending, new version, restart payledger-api and payledger-fakeprovider | Provider webhooks fail until both have it |
| `subscriber-secret` | New version, run the migrate job, restart payledger-fakeprovider | Deliveries are retried until both have it |
| `demo-password` | New version, run the migrate job | The old password stops working |

Run the migrate job with `az containerapp job start -g $RG -n payledger-migrate`. If an app or job still uses the old value, Container Apps hasn't read the new version yet. It checks every 30 minutes, and a deploy makes it check at once.

## Read the database yourself

Nobody but the migrate job and the API can sign in. To make yourself the admin for a while:

```sh
SERVER=$(az sql server list -g $RG --query "[0].name" -o tsv | tr -d '\r')
az sql server ad-admin create -g $RG -s $SERVER -u me -i $(az ad signed-in-user show --query id -o tsv | tr -d '\r')
```

Then use the query editor in the portal, which asks for a firewall rule for your address. **Afterwards** delete that rule and run a deploy: it makes the migrate job the admin again. Until then the migrate job can't sign in.

## The provider report lists old deposits as missing

This is expected after the FakeProvider has slept. It keeps its charges in memory and forgets them when it stops, so every older deposit shows under `missingAtProvider`. Only deposits made since it last started can be compared. Our own reconciliation, balances against entries, isn't affected.

## Take it down

`infra/teardown.sh`, after `infra/teardown.sh --dry-run`. It has to run before Azure disables the trial subscription.
