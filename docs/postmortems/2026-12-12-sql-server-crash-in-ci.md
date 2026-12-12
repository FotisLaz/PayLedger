# SQL Server crashed while starting in CI

## What happened

Five CI attempts went red between 8 and 12 December because one SQL Server test container died while it was starting. Every test of the collection that owned it failed without running. No test of ours failed for its own reasons.

| Run, attempt | Collection | Reason | Last errno | Died after | Started |
|---|---|---|---|---|---|
| 48126291875, 1 | Api, 128 tests | 0x2 | 11 | 1.3 s | with 2 others |
| 48403448279, 1 | Outbox | 0x2 | 11 | 0.9 s | alone, 4 were ready before it |
| 48982470229, 1 | Outbox, 68 tests | 0x2 | 2 | 1.2 s | alone, 4 were ready before it |
| 48985121704, 1 | LargeOutbox, 3 tests | 0x2 | 11 | 0.9 s | alone, 5 were ready before it |
| 48985121704, 2 | Outbox, 68 tests | 0x6 | 2 | 61 s | alone, 4 were ready before it |

I reran the first three and they went green. `gh run list` shows only the latest attempt, so the reruns hid how often it happened.

## Root cause

A fault in SQL Server's own startup, not in our code. The stack traces are inside `sqlpal.dll` and the Windows security service (LSA) that SQL Server on Linux starts before its engine. With 0x2 that service crashes. With 0x6 it doesn't finish starting, and the loader gives up after a minute. All five have the same build stamp. [mssql-docker #974](https://github.com/microsoft/mssql-docker/issues/974) describes both, with matching stacks, and [#977](https://github.com/microsoft/mssql-docker/issues/977) reports the first one on CU10 and CU11.

What the evidence says about the trigger:

- **Load:** probably makes it more likely. In the runs with 7 containers, all 4 crashes hit the ones that start while other tests are running: 4 of 38, against 0 of the 95 others. The reporter of #974 measured 1.7% one at a time and 8.3% with 3 at once.
- **Parallel starts:** not enough to explain it. 4 of our 5 crashed containers started alone.
- **Memory:** nothing points to it. Our logs don't show free memory. The reports in #974 had at least 4 GB free.

I don't know what exactly goes wrong inside SQL Server. Our logs don't show the image digest either, only the tag `2025-latest`.

## Fix

`SqlServerStartup` starts the container for every collection. If it exits with "This program has encountered a fatal error", which both reasons print, it's thrown away and a fresh one starts, 3 at most. Any other failure isn't tried again. Each crash adds a line to the CI run's summary with the collection, the attempt and the reason.

The trade-offs:

- It works around the fault and doesn't fix it. A crash costs a few seconds, and about a minute with 0x6.
- A new SQL Server image that crashes more often would stay green for longer. The summary lines are there to show it.
- It assumes that a fresh container has a new chance. That's what the reports and our reruns suggest, but I haven't measured it.

What lost:

- **Limiting parallel starts:** 4 of the 5 would have crashed anyway.
- **Pinning the image:** #974 reports the crash on CU9, and #977 on CU10-GDR1 and on 17.0.5065.9, which is CU11. In #974 two people saw it on the `ubuntu-22.04` image too. A pin would also hold back the image with a fix.
- **One SQL Server for all collections:** fewer starts, but the one start can still crash. `TransferContentionTests` reads a deadlock counter for the whole server, so it needs its own.

## Prevention

- `SqlServerStartupTests` covers a crash with each of the two real outputs, three crashes in a row, and an exit for another reason. Without the retry, 3 of its 4 tests fail.
- I also ran the whole suite with the first container of all 7 collections crashing on purpose. All 712 tests passed, and the summary had 7 lines.
- **When to remove the retry:** a comment in #974 says the fix comes with SQL Server 2025 CU12. Nothing shows that the account belongs to Microsoft, and CU12 isn't published yet, so I don't rely on it. Once `2025-latest` is CU12 or newer, I look at the summaries of the next 30 CI runs, about 210 starts. If none has a crash line, the retry goes. At the 1.7% from #974 there would be 3 or 4.
- The `loadtest-scripts` job starts one SQL Server through Compose, without this retry. It hasn't crashed there so far.
- Before I call a red run a one-off, I check its earlier attempts with `gh run view <id> --attempt <n>`.
