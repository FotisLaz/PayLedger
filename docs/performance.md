# Performance

Step 9 load-tested the API's transfers and history with k6, looked for the bottleneck before changing anything, and made one change: transfers read their two accounts with a locking read (ADR 0013). Every number here comes from a run on this machine. Each table shows the median of 3 runs with the min and max next to it. None of them come from Azure: Docker Desktop on a 16-thread desktop says nothing about a quarter of a vCPU and a serverless database.

## Setup and conditions

- Machine: AMD Ryzen 7 9700X (8 cores, 16 threads), 30.9 GiB RAM, Windows 11. Docker Desktop 29.9.3 on WSL2 with no `.wslconfig`, so the VM sees 16 CPUs and 15.1 GiB.
- Everything runs on that machine and shares its CPUs: SQL Server 2025 (Developer), the API, FakeProvider and k6. k6 is `grafana/k6:2.4.0`, runs inside the compose network and calls `http://api:8080`, so Docker Desktop's port forwarding isn't in the numbers.
- API: the Release image from `src/PayLedger.Api/Dockerfile`, `ASPNETCORE_ENVIRONMENT=Production`. Telemetry export was off in the measured runs (no OTLP endpoint); the instrumentation still ran.
- The per-user money-movement rate limit was raised from 20 to 1,000,000 per 10 seconds in the load-test override only (`loadtest/compose.loadtest.yml`), because every load account belongs to one user. The default didn't change.
- The outbox dispatcher kept running and sent each `transfer.completed` webhook to FakeProvider, as it does in compose.
- Data, seeded by `loadtest/sql/seed.sql`: 278 accounts, 1,000,225 transactions and 2,000,450 ledger entries. The 20 history accounts hold 1,899,668 entries, about 95,000 each, spread over a year: about 90% transfers and 10% deposits.
- SQL Server memory: `max server memory` is the default (no cap), the committed target was 11.1 GB, and the database used 718 MB at the start of a run and about 1.1 GB after a spread run. The whole database stayed in the buffer pool and Query Store showed 0 physical reads per statement, so logical reads are the metric that matters here, not disk reads.
- Every run starts from the same data. Before each run the script restores one base backup, reads every index into the buffer pool and restarts the API. The after phase restored the before phase's backup, so both phases start from the same rows.
- Each run is a 30-second warm-up at 10 VUs, then wait stats, latch stats and Query Store are cleared, then 60 seconds at 50 VUs with no think time (a closed model). Requests per second is requests divided by 60. The scenarios ran round-robin: spread, hot, history, three times over.
- After every run, `GET /api/v1/reconciliation` reported the ledger balanced: 18 measured runs and 6 diagnostic runs, with 0 account mismatches and 0 unbalanced transactions.
- Scripts and app: the before runs used commit `2812f75` and the after runs `1547cdd`. Results are saved in `loadtest/results/` (gitignored).

## Limits

- Every load account belongs to alice. So all idempotency keys share one `UserId`, and all VUs use one token.
- One closed model at one load level (50 VUs). It finds a ceiling at that concurrency, not how latency grows with load.
- k6, the API and SQL Server share 16 threads. In the history scenario the API alone used about 5.7 cores.
- The log sits on Docker Desktop's virtual disk, and its flush (fsync) sets the commit cost of every transfer. The average `PREEMPTIVE_OS_FLUSHFILEBUFFERS` wait was 6.1 to 7.5 ms in the spread runs and 3.9 to 4.2 ms in the hot runs, across both phases. Azure SQL will have different numbers.
- The run-to-run spread is about 10% for spread: an earlier set of the same 9 runs had a spread median of 1,319 requests/s against 1,476 in the set below. I re-ran that set because my wait filter had hidden the log flush waits, and I only report the second set.

## Results

**Spread**: VU n moves 1.00 back and forth between its own two accounts, so no two VUs share a row.

| | p50 ms | p95 ms | p99 ms | Requests/s | 409 | Errors |
|---|---|---|---|---|---|---|
| Before | 32.2 (31.7–34.1) | 47.0 (45.2–50.7) | 57.6 (54.3–63.1) | 1,476 (1,391–1,505) | 0% | 0% |
| After | 33.0 (31.0–33.5) | 51.6 (50.0–52.2) | 64.4 (63.8–64.6) | 1,417 (1,407–1,493) | 0% | 0% |

Spread runs the changed code: every transfer now takes a shared lock on both accounts, even when nobody else is writing them. At the median, p95 rose 4.6 ms (51.6 ms is above the before max of 50.7, though the ranges overlap), p99 rose 6.8 ms and is outside the range, and requests/s fell 4%. History, which doesn't run the changed code, ran about 4% faster in the after phase, so the drift between the phases would have made spread faster, not slower. Spread looks slightly slower in the after phase, against the direction of the drift, so the locking read may cost a little on the uncontended path. Only p99 is outside the range, so it isn't proven, and I didn't measure it further.

**Hot**: all 50 VUs debit the same account, each into its own destination. 409s aren't retried.

| | Successful transfers/s | Requests/s | 409 rate | Conflicts per success | p50 ms | p95 ms | p99 ms |
|---|---|---|---|---|---|---|---|
| Before | 115.4 (113.7–120.7) | 227 (224–232) | 49.1% (48.0–49.2%) | 5.77 (5.58–5.91) | 266 (259–266) | 448 (443–457) | 521 (501–534) |
| After | 128.9 (120.3–130.2) | 217 (208–219) | 40.6% (40.6–42.3%) | 4.78 (4.77–5.13) | 255 (254–272) | 473 (465–481) | 539 (519–555) |

Errors (5xx and other 4xx) were 0% in every run. Conflicts come from `transfer_conflicts_total`, read with dotnet-counters, divided by the successful transfers of the same run.

- The 409 rate and the conflicts per successful transfer dropped outside the run-to-run range.
- Successful transfers per second rose 12% at the median. That's larger than the 3.9% phase drift that history shows, but part of it may be that drift, and the ranges still overlap (the slowest after run, 120.3/s, is below the fastest before run, 120.7/s). It isn't a proven throughput gain.
- p95 got 25 ms worse, outside the range. That's the trade-off. Total requests/s dropped too.
- p50 and p99 stayed within the range.
- 409s aren't quick: they come after 5 attempts with backoff. From the k6 averages, a 409 took 352 to 360 ms before and 380 to 390 ms after, and a successful transfer 90 to 92 ms before and 125 to 131 ms after. The successful ones now include their wait on the locking read.

**History**: each iteration reads the first page of 50 entries of one history account and follows `nextCursor` for up to 4 more pages. 7 in 10 iterations are unfiltered, 2 in 10 filter on the last 30 days and 1 in 10 on `type=Deposit`.

| | p50 ms | p95 ms | p99 ms | Requests/s | Errors |
|---|---|---|---|---|---|
| Before | 8.7 (8.4–8.8) | 14.9 (14.4–15.2) | 19.5 (18.4–20.0) | 5,325 (5,256–5,481) | 0% |
| After | 8.3 (8.3–8.4) | 14.3 (14.1–14.4) | 18.6 (18.2–18.9) | 5,533 (5,527–5,573) | 0% |

History is the control: it doesn't run the changed code. p50, p95 and p99 overlap or touch the before range, but requests/s came out 46/s above it: 3.9% faster at the median (5,325 to 5,533), with latencies 4.0 to 4.6% lower. With no code change on this path, about 4% is how much two phases differ on their own on this machine, and here the after phase was the faster one.

## What the evidence showed

Wait stats were cleared after the warm-up. Index stats can't be cleared, so they're the difference from a snapshot taken at the same moment.

**Spread is bound by commits.** About 97% of SQL Server's wait time was the transaction log flush, and each transfer commits twice: the idempotency claim on its own, then the transfer.

```
wait_type                       tasks    wait_ms   pct  avg_ms
PREEMPTIVE_OS_FLUSHFILEBUFFERS  185133   1206874  68.6    6.52
WRITELOG                        180694    491944  28.0    2.72
PAGELATCH_SH                     30962     23630   1.3    0.76
PAGELATCH_EX                     40040     22308   1.3    0.56
```

The claim `INSERT` runs in 0.15 ms on the server (Query Store) but takes 12.0 ms at p50 from the API's side (SqlClient's `db.client.operation.duration`), because that includes its commit. The outbox insert hypothesis didn't hold up: `PAGELATCH_EX` is there, but it's 1.3% of waits and 15 s of latch time on `IX_OutboxMessages_CreatedAt` in 60 s, so `OPTIMIZE_FOR_SEQUENTIAL_KEY` wasn't worth it. The idempotency record's page splits cost 0.4 s of latch time. No log lines were written during the spread or history windows, so per-request logging wasn't a cost.

**Hot is bound by conflicts that can't succeed.**

```
wait_type                       tasks    wait_ms   pct  avg_ms
LCK_M_U                          37285    173182  41.2    4.64
PREEMPTIVE_OS_FLUSHFILEBUFFERS   39375    164326  39.1    4.17
WRITELOG                         36293     34033   8.1    0.94
```

There were 37,285 update-lock waits and 39,922 conflicts for 6,869 transfers that went through. A transfer read the account from the READ_COMMITTED_SNAPSHOT version, so it got the row another transfer was in the middle of replacing. Its `UPDATE` then waited for that commit and failed the rowversion check. The `UPDATE` of the hot account had the highest total duration of any statement: 162 s in the 60 s window, almost all of it lock wait.

**History is bound by CPU.** The plan is a backward seek of the clustered index `(AccountId, CreatedAt, Id)` with one seek into `LedgerTransactions` per row, about 170 logical reads per page. The `type=Deposit` filter can only be checked after that join, so it reads 908 to 1,058 entries to return 51 and costs about 3,000 logical reads. But it was only 2 ms slower at p50 end to end (10.5 ms against 8.4 unfiltered). SQL Server waited 5.9 s in total over the 60 s window, while the API used about 5.7 cores.

**First-chance exceptions.** dotnet-counters showed about 721,000 `DbUpdateConcurrencyException` first-chance exceptions per hot run, 18.06 per conflict in all six hot runs. To find out why, I forced one real conflict in an integration test (outside the repo) and recorded each first-chance event with the method it came from. There were exactly 18: one throw in EF Core's batch code, 15 rethrows as the exception passes up through EF Core's async methods, and 2 in `OptimisticRetry`. Each conflict costs 18 exception dispatches, not one.

## The change, what it did and why it's kept

`TransferExecutor` now loads the two accounts with `SELECT * FROM [Accounts] WITH (READCOMMITTEDLOCK) WHERE [Id] IN (...)` through a parameterized `FromSql` (ADR 0013). The read waits for an uncommitted write to the same rows and then reads what that write committed, so its rowversion is current. It runs before SaveChanges opens the transaction, so nothing is held while it waits. The rowversion check, the bounded retry, the single transaction and the idempotency claim didn't change, and there's no schema change. A test checks that a transfer blocked behind another writer waits on this read with no open transaction and no exclusive lock, and then goes through with 0 conflicts. Before the change it waited on its `UPDATE` instead and conflicted once.

On the hot account it cut the 409 rate from 49.1% to 40.6% and the conflicts per successful transfer from 5.77 to 4.78, both outside the run-to-run range. It didn't prove a throughput gain, and p95 got 25 ms worse. I kept it because each 409 is a request the client has to send again, and each conflict is wasted work in the API and SQL Server: a read, a batch that rolls back, and 18 exception dispatches.

It helped less than I expected. After the change the hot run's waits were:

```
wait_type                       tasks    wait_ms   pct  avg_ms
LCK_M_U                          37643    242916  38.5    6.45
LCK_M_S                          34580    168332  26.7    4.87
PREEMPTIVE_OS_FLUSHFILEBUFFERS   36528    154926  24.6    4.24
```

A likely explanation, not a proven one: when a writer commits, the reads waiting on it are released together, read the same new version and race to update it again, so one wins and the others conflict. It's supported by `LCK_M_S` waits going from 1,685 to 34,580 in run 2 of each phase, about 4.8 per successful commit, the same as the conflicts per success. I didn't trace which reads conflicted with which.

## What wasn't tried

- Making commits cheaper. Delayed durability would give up durability. Folding the idempotency claim into the transfer's transaction would end the 409 for a request with the same key that is still in progress, which is a rule.
- Queueing writers on a hot account, for example a single writer per account. ADR 0003 notes it gives the best throughput on a hot account, but it turns every transfer into asynchronous work.
- Measuring how long the hot account's exclusive lock is held, from its `UPDATE` to the end of the commit, with an Extended Events session on its key. That would give the serial ceiling of one account in transfers per second. The data here can't give it: the client-side timings don't cover the commit, and the log flush waits can't be tied to one commit.
- `UPDLOCK` held until the commit. It would serialize the writers instead of letting them conflict, but it makes the concurrency pessimistic, and two transfers going A to B and B to A can deadlock unless every code path locks in the same order (ADR 0003).
- A single-statement balance update instead of the locking read (ADR 0013).
- Tuning `OptimisticRetry`'s 5 attempts or its backoff. That trades 409s for latency rather than removing work.
- `OPTIMIZE_FOR_SEQUENTIAL_KEY` on the outbox: its latch waits were too small (see above).
- Copying the transaction type onto ledger entries so `type` filters don't need the join. It's 2 ms on a CPU-bound endpoint, and it would mean a backfill of 2 million rows.
- The outbox dispatcher's throughput. After 60 seconds of spread, about 50,000 messages were waiting to be dispatched, and the claim query read about 2,600 pages and took 11.8 ms per call while the backlog was large. In one extra spread run (after phase; the change doesn't touch the outbox), the backlog took 10 min 32 s to drain after the window ended. The messages were expanded into deliveries within 2 minutes, peaking at 94,424 pending deliveries, and FakeProvider's subscriber then received about 180 a second. Webhooks are at least once and can be late, so nothing breaks, but a subscriber gets `transfer.completed` minutes after the transfer at this rate.
