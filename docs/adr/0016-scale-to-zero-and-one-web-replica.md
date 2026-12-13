# 0016: Scale to zero, and one Web replica

## Status

Accepted. Amended by 0020.

## Context

The Azure deployment is a demo that runs for one month and should cost about 0 EUR. Container Apps charges nothing at zero replicas. Azure SQL's free offer gives 100,000 vCore seconds a month and pauses after 15 idle minutes. But the API polls its outbox every second, and the Web app keeps sessions, Data Protection keys and the transfer form's keys in memory.

## Decision

All three apps run with min 0 and max 1 replica, at 0.25 vCPU and 0.5 GiB. Only the Web app is public, and its login page doesn't call the API, so a bot that only loads pages can't wake SQL. One that posts logins can.

Keeping one replica awake lost on cost. A slower outbox poll lost because SQL bills at least 0.67 vCore whenever it's online, however little runs. The minute poll of ADR 0014 adds nothing on top. More than one Web replica lost because it needs session affinity, a shared key ring and a shared session store, for three demo users. If something holds an app awake, I stop it by hand instead of building a fix.

## Consequences

- Outbox, recovery, reconciliation and outbound webhooks run only while the API is awake. They catch up on the next visit.
- One wake-up costs about 810 vCore seconds (5 minutes until the API stops, 15 until SQL pauses). That is about 120 wake-ups a month. An API that never slept would use up the month in under two days, and then the database pauses until the 1st.
- The Web app alone, awake all month, uses 13.39 EUR after the free grant; all three apps 50.01 EUR. During the trial credit that can't become a charge: at worst the credit runs out and Azure stops the apps.
- When the Web app stops, everyone is signed out and `TransferKeyStore` is gone. If a transfer's result was unknown and the user sends it again after that, it gets a new key and can move money twice. They have to check the account's history first.
- Every API replica would have its own rate limit counters. The outbox and recovery claims are safe with more than one.
- The FakeProvider forgets its charges when it stops. A deposit whose webhook was lost that way stays Pending for a person (ADR 0014).
