#!/usr/bin/env bash
# Starts a Container Apps job, waits for it, prints its output, and fails if the job failed.
#
# Usage: RESOURCE_GROUP=payledger JOB_LOGS_EXTENSION_DIR=<folder> run-job.sh <job> <container>
#
# The folder holds the preview containerapp extension, which only the output needs. Without it the job still runs.
set -euo pipefail

job="${1:?usage: run-job.sh <job> <container>}"
container="${2:?usage: run-job.sh <job> <container>}"
: "${RESOURCE_GROUP:?Set RESOURCE_GROUP}"

execution=$(az containerapp job start --resource-group "$RESOURCE_GROUP" --name "$job" --query name --output tsv | tr -d '\r')
echo "Started $execution"

# The job itself stops after 15 minutes.
status=Running
deadline=$((SECONDS + 1200))
while [ "$SECONDS" -lt "$deadline" ]; do
  status=$(az containerapp job execution show --resource-group "$RESOURCE_GROUP" --name "$job" --job-execution-name "$execution" \
    --query properties.status --output tsv | tr -d '\r')
  case "$status" in Succeeded | Failed | Stopped | Degraded) break ;; esac
  sleep 10
done

# The deploy log is public, and an exception in the job can name a host.
hide_hosts() { sed -E 's/[A-Za-z0-9.-]+\.(azurecontainerapps\.io|database\.windows\.net|vault\.azure\.net)/<host>/g'; }

AZURE_EXTENSION_DIR="${JOB_LOGS_EXTENSION_DIR:-}" az containerapp job logs show --resource-group "$RESOURCE_GROUP" --name "$job" --execution "$execution" --container "$container" \
  --tail 100 --format text 2>&1 | hide_hosts || echo "No output from the job any more. It is also in Log Analytics, table ContainerAppConsoleLogs."

echo "$execution: $status"
[ "$status" = Succeeded ]
