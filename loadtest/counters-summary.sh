#!/usr/bin/env bash
# Sums or takes the max of the dotnet-counters CSV over the measured window that run.sh wrote to run.txt.
#   loadtest/counters-summary.sh loadtest/results/<phase>/<run>
set -euo pipefail
dir=$1
start=$(sed -n 's/^measured_start=//p' "$dir/run.txt")
end=$(sed -n 's/^measured_end=\([^ ]*\).*/\1/p' "$dir/run.txt")

awk -F, -v start="$start" -v end="$end" '
  NR == 1 { next }
  {
    # 12/07/2026 19:31:33 -> 2026-12-07T19:31:33Z, so it compares as a string with the window.
    split($1, dt, " "); split(dt[1], d, "/")
    ts = d[3] "-" d[1] "-" d[2] "T" dt[2] "Z"
    if (ts <= start || ts > end) next
    name = $3; value = $NF + 0
    sum[name] += value
    if (!(name in max) || value > max[name]) max[name] = value
  }
  function show(label, name, kind) {
    if (kind == "sum") printf "%-34s %s\n", label, (name in sum ? sum[name] : 0)
    else printf "%-34s %s\n", label, (name in max ? max[name] : 0)
  }
  END {
    show("transfer_conflicts_total", "transfer_conflicts_total ({conflict} / 1 sec)", "sum")
    for (n in sum) if (n ~ /^transfers_total/) printf "%-34s %s\n", "transfers_total " substr(n, index(n, "outcome=")), sum[n]
    show("thread pool queue length (max)", "dotnet.thread_pool.queue.length ({work_item})", "max")
    show("thread pool threads (max)", "dotnet.thread_pool.thread.count ({thread})", "max")
    show("lock contentions (sum)", "dotnet.monitor.lock_contentions ({contention} / 1 sec)", "sum")
    show("GC pause seconds (sum)", "dotnet.gc.pause.time (s / 1 sec)", "sum")
    show("gen2 collections (sum)", "dotnet.gc.collections ({collection} / 1 sec)[gc.heap.generation=gen2]", "sum")
    show("CPU user seconds (sum)", "dotnet.process.cpu.time (s / 1 sec)[cpu.mode=user]", "sum")
    show("CPU system seconds (sum)", "dotnet.process.cpu.time (s / 1 sec)[cpu.mode=system]", "sum")
    show("pooled connections (max)", "Number of connections managed by the connection pool (Count)", "max")
    show("connections in use (max)", "Active connections retrieved from the connection pool (Count)", "max")
    show("outbox_pending messages (max)", "outbox_pending ({item})[stage=message]", "max")
    show("outbox_pending deliveries (max)", "outbox_pending ({item})[stage=delivery]", "max")
    for (n in sum) if (n ~ /^dotnet.exceptions/) printf "%-34s %s\n", "exceptions " substr(n, index(n, "[")), sum[n]
  }' "$dir/counters.csv"
