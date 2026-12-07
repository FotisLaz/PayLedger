#!/usr/bin/env bash
# One run: restore the phase's base backup, restart the API, warm up, reset the SQL stats, measure, collect, reconcile.
#   loadtest/run.sh <phase> <spread|hot|history> <n> [measured|diag]
# diag also saves actual plans and exports telemetry to the Aspire Dashboard. It isn't counted in the medians.
phase=$1
scenario=$2
n=$3
mode=${4:-measured}
project="plload-$phase"
source "$(dirname "$0")/lib.sh"

case $scenario in
  spread | hot) script=transfers.js ;;
  history) script=history.js ;;
  *) echo "Unknown scenario $scenario" >&2; exit 2 ;;
esac

name="$scenario-$n"
export LOADTEST_OTLP_ENDPOINT=""
if [ "$mode" = diag ]; then
  name="$scenario-diag-$n"
  export LOADTEST_OTLP_ENDPOINT="http://aspire-dashboard:18889"
  compose --profile diag up -d aspire-dashboard
else
  compose --profile diag stop aspire-dashboard > /dev/null 2>&1 || true
fi
out="loadtest/results/$phase/$name"
results="/results/$phase/$name"
mkdir -p "$out"
log() { echo "$1" | tee -a "$out/run.txt"; }

log "phase=$phase scenario=$scenario run=$n mode=$mode git=$(git rev-parse --short HEAD) started=$(date -u +%FT%TZ)"

compose stop api
docker run --rm -v "${project}_diag:/tmp" --entrypoint sh "$diag_image" -c 'rm -f /tmp/dotnet-diagnostic-*'
sql -Q "RESTORE DATABASE PayLedgerLoad FROM DISK = N'/var/opt/mssql/backup/base.bak' WITH REPLACE" > /dev/null
if [ "$mode" = diag ]; then
  sql -d PayLedgerLoad -Q "ALTER DATABASE SCOPED CONFIGURATION SET LAST_QUERY_PLAN_STATS = ON"
fi
sql -d PayLedgerLoad -i /loadtest/sql/warm-cache.sql > /dev/null
compose up -d --no-deps --wait api
log "api image=$(docker inspect --format '{{.Image}}' "$(compose ps -q api)")"

counters=System.Runtime,Microsoft.AspNetCore.Hosting,Microsoft.Data.SqlClient.EventSource,PayLedger.Api
histograms=10
if [ "$mode" = diag ]; then
  # Client-side SQL command time and EF Core's own counters, to split a request's time between the API and SQL Server.
  # dotnet-counters drops histograms past --maxHistograms, and every route and SQL statement shape is one.
  counters="$counters,OpenTelemetry.Instrumentation.SqlClient,Microsoft.EntityFrameworkCore"
  histograms=50
fi
docker rm -f "$project-counters" > /dev/null 2>&1 || true
docker run -d --name "$project-counters" --pid "container:$(compose ps -q api)" \
  -v "${project}_diag:/tmp" -v "$(host_path "$out"):/out" "$diag_image" \
  collect -p 1 --format csv -o /out/counters.csv --refresh-interval 1 --maxHistograms "$histograms" --counters "$counters" > /dev/null

k6 -e SCENARIO="$scenario" -e VUS=10 -e DURATION=30s "$script" > "$out/warmup.txt" 2>&1
sql -d PayLedgerLoad -h -1 -i /loadtest/sql/diag-reset.sql > /dev/null

start=$(date -u +%FT%TZ)
log "measured_start=$start"
status=0
k6 -e SCENARIO="$scenario" -e VUS=50 -e DURATION=60s -e SUMMARY="$results/summary.json" "$script" 2>&1 | tee "$out/k6.txt" || status=$?
end=$(date -u +%FT%TZ)
log "measured_end=$end k6_exit=$status"

sql -d PayLedgerLoad -W -s "|" -i /loadtest/sql/diag-collect.sql > "$out/diag.txt"
if [ "$mode" = diag ]; then
  sql -d PayLedgerLoad -y 0 -i /loadtest/sql/plans.sql > "$out/plans.txt"
fi

docker kill --signal=INT "$project-counters" > /dev/null
docker wait "$project-counters" > /dev/null
docker rm "$project-counters" > /dev/null

log "api_log_lines_in_window=$(docker logs --since "$start" --until "$end" "$(compose ps -q api)" 2>&1 | wc -l)"

k6 -e SUMMARY="$results/reconciliation.json" reconcile.js 2>&1 | tee -a "$out/run.txt"
