# PayLedger

PayLedger is a payments and ledger backend built with .NET 10, ASP.NET Core and SQL Server. It keeps a double-entry ledger with demo JWT auth, an accounts API, transfers between accounts that share a currency, card deposits through a fake external processor with signed webhooks, paged transaction history, an Admin reconciliation check, signed outbound webhooks sent through a transactional outbox, and a Blazor dashboard that calls the API over HTTP. Each transfer runs in one database transaction, uses optimistic concurrency with a bounded retry, and takes an `Idempotency-Key` so a retried request doesn't move money twice. Deposits use the deposit id as the processor's idempotency key, so a retry or a timeout can't charge a card twice. It's built in steps; the Roadmap below lists what's done and what comes next.

## Features

- Health endpoints: `/health/live` and `/health/ready` (checks SQL Server).
- Double-entry ledger domain: accounts, transactions and entries, with amounts stored as `long` minor units per currency.
- Ledger invariants enforced in code (at least two entries, sum to zero, one currency, no overdraft past the limit) and by SQL check constraints.
- Append-only ledger entries and a `rowversion` concurrency token on accounts.
- EF Core migrations applied on startup in Docker and Development, with seeded demo users and accounts.
- Demo JWT auth: `POST /api/v1/auth/token` for seeded users with the Customer or Admin role (PBKDF2-hashed passwords).
- Accounts API under `/api/v1`: create an account, get an account, and list my accounts with keyset pagination.
- Resource-based authorization: customers only see their own accounts (anyone else's is a 404), Admins see all.
- Validation errors and auth failures returned as ProblemDetails.
- Transfers: `POST /api/v1/transfers` moves money between two same-currency accounts as one double-entry transaction, only from an account you own.
- Optimistic concurrency on transfers: a `rowversion` conflict is retried up to 5 times with jitter, then returns 409.
- `Idempotency-Key` on transfers: same key and body replays the stored response, a different body is 422, a request still in progress is 409.
- Rate limiting: transfers and deposits share one limit per user, and `POST /api/v1/auth/token` is limited per IP. Both answer with 429 ProblemDetails and `Retry-After`.
- READ_COMMITTED_SNAPSHOT on the database, so reads don't block transfers.
- Transaction history: `GET /api/v1/accounts/{id}/history`, newest first with keyset pagination, for the owner or an Admin (anyone else gets a 404).
- History filters: UTC date range (`from` inclusive, `to` exclusive) and transaction type.
- Reconciliation: `GET /api/v1/reconciliation` (Admin only) checks every balance against its entries and every transaction for at least two entries that sum to zero.
- Reconciliation reads in one SNAPSHOT transaction, so transfers in flight never show up as false mismatches.
- A background job runs reconciliation every 15 minutes and logs any mismatch as an error.
- Deposits: `POST /api/v1/deposits` (Customer, own account) stores a Pending deposit, then charges the card provider with the deposit id as its idempotency key, and returns 202.
- `GET /api/v1/deposits/{id}` shows a deposit's current status to the account owner or an Admin.
- Provider client with the standard resilience handler: per-attempt and total timeouts, retries with jitter and a circuit breaker. An outage leaves the deposit Pending and returns 503, and a retry with the same key reuses the deposit.
- Signed provider webhook `POST /api/v1/webhooks/provider`: HMAC-SHA256 over timestamp and body, a 5 minute tolerance, and each event applied exactly once.
- A successful deposit posts a double-entry Deposit transaction that credits the account and debits a per-currency provider settlement account. History and reconciliation include it.
- FakeProvider simulates the card processor: idempotent `POST /charges`, configurable latency, failure and decline rates, and signed webhooks that are retried on failure.
- Transactional outbox: `transfer.completed`, `deposit.succeeded` and `deposit.failed` events are written in the same database transaction as the money change.
- Outbox dispatcher: a background service expands each event into one delivery per active subscription and sends signed webhooks at least once, with exponential backoff and jitter, then dead-letters after 10 attempts.
- Safe to scale out: dispatchers claim work with `UPDLOCK, READPAST` and a lease, so two API instances don't send the same delivery.
- Webhook subscriptions (Admin): `POST /api/v1/webhook-subscriptions` returns a generated signing secret once, and `DELETE` deactivates a subscription and cancels its pending deliveries.
- Subscriber URLs must be https on a public host, and the client refuses private and internal addresses again when it connects.
- FakeProvider's `/subscriber` checks the signature of each delivery and lists the last 50, to see webhooks by hand in compose.
- OpenTelemetry traces, metrics and logs for ASP.NET Core, HttpClient and SQL commands, exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.
- Aspire Dashboard in compose on `127.0.0.1:18888`, with browser token login and nothing in the repo.
- Telemetry carries no secrets or personal data: no SQL parameters, bodies, headers, Idempotency-Keys or subscriber URL paths, checked by a test.
- Logs carry TraceId and SpanId, and ProblemDetails `traceId` is the request's trace id.
- Each webhook delivery attempt is its own trace with a span link back to the request that wrote the event (stored on the outbox message).
- Metrics: `transfers_total` by outcome, `transfer_conflicts_total`, and `outbox_pending` by stage.
- A dead telemetry backend doesn't slow requests, and each flush on shutdown gives up after 3 seconds (8.6 s in total in the test).
- Blazor dashboard (MudBlazor) on http://localhost:8082 (bound to 127.0.0.1): login, my accounts, account history with keyset paging, a transfer form and an Admin reconciliation page.
- Dashboard login is a static SSR form with antiforgery. The API token stays in server memory, and the browser only gets an HttpOnly, Secure, SameSite=Strict session cookie (ADR 0011).
- An expired session or an API 401 sends the user to the login page with a message, not to an error page.
- Transfer form: amounts typed as `25.00` and turned into minor units without floating point, one `Idempotency-Key` per submission that a retry reuses, and replays shown as "Already sent".
- Dashboard errors show the API's ProblemDetails title, detail and traceId, never a stack trace.
- Dashboard API client with the standard resilience handler. It doesn't retry 429, and its total timeout stays under the 30 second idempotency lease.
- A click in the dashboard and the API calls it makes show up as one trace in the Aspire Dashboard.
- The account page is InteractiveAuto, from its own `PayLedger.Web.Client` project. Every other interactive page is Server, so the account page runs in WebAssembly only on a full load (reload, new tab, typed URL) once the runtime is cached, and on Server otherwise (ADR 0012).
- In WebAssembly the account page calls the Web app's own `/bff` endpoints with the session cookie, and the Web app calls the API with the token. Only the user's name and role reach the browser (ADR 0012).
- The BFF answers an anonymous or expired call with a 401 ProblemDetails, never a redirect, and the page reloads into the login page. No BFF answer is cached.
- CI runs the published web image and checks that it serves the WebAssembly runtime and the Client assembly.
- Deposit recovery: a background worker looks up deposits still Pending after 5 minutes at the provider (`GET /charges?reference=`) and resolves them through the same code as the webhook, so a lost webhook no longer leaves a deposit Pending (ADR 0014).
- A provider outage never fails a deposit. When the provider has no charge, a deposit without a charge id fails after 15 minutes, and one with a charge id stays Pending for a person to resolve.
- From 5 minutes on, a same-key retry of a deposit returns its current state instead of calling the provider again, so no late charge of ours can race the worker.
- Admin provider report: `GET /api/v1/reconciliation/provider?from=&to=` compares deposits with the provider's charges and lists charges missing on our side, deposits missing at the provider, and status, amount, currency or charge id mismatches. It only reports.
- `deposits_pending_overdue` metric and one root `deposit recovery` span per worker run, with counts only.
- FakeProvider: one charge per deposit id, lookups by reference and by time window, and `FAKEPROVIDER_WEBHOOK_DROP_RATE` to lose webhooks on purpose.
- Dropped connections and transient Azure SQL errors are retried inside the request, in every environment. A transfer whose commit went through before the connection dropped returns its stored response (ADR 0018).
- A database that stays away gets a 503 `database-unavailable` ProblemDetails, also when Azure SQL's free allowance for the month is used up.
- In Azure, a paused database is waited for inside one connection open for up to 100 seconds, and the login page says the first sign-in can take up to 3 minutes (ADR 0021, 0022).
- Login limit per browser behind trusted proxies. `X-Forwarded-*` headers are ignored unless `ReverseProxy:TrustedNetworks` names the proxy (ADR 0019).
- `dotnet PayLedger.Api.dll migrate` applies the migrations and the demo data and exits. It refuses to create a missing database.
- Azure deployment in Bicep: Container Apps that scale to zero, Azure SQL's free offer with Entra-only sign-in, Key Vault, and alerts (ADR 0015, 0016 and 0020).
- Deploy workflow with OIDC and no stored Azure credential. It deploys only commits that CI passed on main, by commit sha, and ends with a smoke run (ADR 0017).
- Load tests with k6 for transfers (spread and one hot account) and history, against a separate compose project with seeded data, plus a CI job that runs each script once.
- Transfers read their accounts with a locking read, so they don't start from a version another transfer is replacing. On a hot account it cut the 409 rate from 49% to 41%, with no proven throughput gain and p95 25 ms worse. Uncontended transfers may be slightly slower, though that isn't proven (ADR 0013, [performance](docs/performance.md)).

## Roadmap

- [x] Step 0, skeleton: solution layout, health checks, Docker Compose and CI.
- [x] Step 1, ledger domain: accounts, transactions and entries, EF Core migrations and seed data.
- [x] Step 2, accounts API: demo JWT auth, account endpoints and per-user authorization.
- [x] Step 3, transfers: double-entry transfers, optimistic concurrency, idempotency keys and rate limiting.
- [x] Step 4, history and reconciliation: paged transaction history and an Admin check that balances match entries.
- [x] Step 5, deposits: a fake card processor, a resilient HTTP client and signed inbound webhooks.
- [x] Step 6, outbox: outbound webhooks written in the same transaction and sent by a background dispatcher with retries.
- [x] Step 7, observability: OpenTelemetry traces, metrics and structured logs in the Aspire Dashboard.
- [x] Step 8, dashboard: a Blazor app for accounts, history, transfers and reconciliation.
- [x] Step 8b, WebAssembly history page: the account page runs as InteractiveAuto and calls a backend-for-frontend in WebAssembly.
- [x] Step 9, load test: k6 scripts and one optimization with p50, p95 and RPS before and after.
- [x] Deposit recovery, between Step 9 and 10: a worker that resolves Pending deposits and an Admin report against the provider's charges.
- [x] Step 10, Azure: Bicep for Container Apps and Azure SQL, deployed from GitHub Actions with OIDC.
- [ ] Step 11, docs: architecture diagram, screenshots and links to the design docs.

Design docs: [ADRs](docs/adr/), [failure modes](docs/failure-modes.md), [postmortems](docs/postmortems/), [problem types](docs/problems.md), [runbook](docs/runbook.md) and [the Azure deployment](docs/deploy.md).

## Running locally

Prerequisites: .NET 10 SDK and Docker.

```bash
cp .env.example .env        # then set MSSQL_SA_PASSWORD, JWT_SIGNING_KEY, DEMO_USER_PASSWORD, PROVIDER_WEBHOOK_SECRET and WEBHOOK_SUBSCRIBER_SECRET
docker compose up -d --build
curl http://localhost:8080/health/ready
```

API docs (Development): http://localhost:8080/scalar/v1

Dashboard: http://localhost:8082. Sign in as `alice`, `bob` or `admin` with `DEMO_USER_PASSWORD`. The session cookie is Secure; plain http was tested on `localhost` and `127.0.0.1` in a Chromium browser. To send money to Bob, sign in as `bob` in a private window and copy his account id from My accounts, then paste it as "To account id". The dashboard has no secrets of its own. To run it outside Docker against the compose API: `dotnet run --project src/PayLedger.Web`.

To run the API outside Docker against the compose SQL Server:

```bash
dotnet user-secrets set "Database:ConnectionString" "Server=localhost,1433;Database=PayLedger;User Id=sa;Password=<password>;TrustServerCertificate=True" --project src/PayLedger.Api
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 48)" --project src/PayLedger.Api
dotnet user-secrets set "Database:DemoUserPassword" "<demo password>" --project src/PayLedger.Api
dotnet user-secrets set "Provider:WebhookSecret" "<same value as PROVIDER_WEBHOOK_SECRET>" --project src/PayLedger.Api
dotnet run --project src/PayLedger.Api
```

In Development the API applies migrations and seeds demo users and accounts on startup (`Database:ApplyMigrationsOnStartup` and `Database:SeedDemoData`). The seeded users are `alice` and `bob` (Customer) and `admin` (Admin), all with `DEMO_USER_PASSWORD`.

## API example

```bash
TOKEN=$(curl -s -X POST http://localhost:8080/api/v1/auth/token \
  -H 'Content-Type: application/json' \
  -d '{"userName":"alice","password":"<demo password>"}' | jq -r .accessToken)

curl -s http://localhost:8080/api/v1/accounts -H "Authorization: Bearer $TOKEN"

curl -s -X POST http://localhost:8080/api/v1/accounts \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"name":"Savings","currency":"EUR"}'

curl -s -X POST http://localhost:8080/api/v1/transfers \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -H "Idempotency-Key: $(uuidgen)" \
  -d '{"sourceAccountId":"<your account id>","destinationAccountId":"<other account id>","amount":2500,"currency":"EUR"}'
```

Send the same `Idempotency-Key` again to get the stored response back instead of a second transfer.

```bash
curl -s -X POST http://localhost:8080/api/v1/deposits \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -H "Idempotency-Key: $(uuidgen)" \
  -d '{"accountId":"<your account id>","amount":5000,"currency":"EUR"}'

curl -s http://localhost:8080/api/v1/deposits/<deposit id> -H "Authorization: Bearer $TOKEN"
```

A deposit answers 202 with status `Pending`. About 2 seconds later FakeProvider calls the webhook, and the GET shows `Succeeded`, or `Failed` for the 10% of charges it declines. Set `FAKEPROVIDER_FAILURE_RATE=1` in `.env` to see the 503 when the provider is down. Set `FAKEPROVIDER_WEBHOOK_DROP_RATE=1` to lose the webhook: the deposit stays Pending until the recovery worker resolves it, 5 to 6 minutes after it was made.

```bash
curl -s "http://localhost:8080/api/v1/accounts/<your account id>/history?limit=20&type=Transfer&from=2026-12-01" \
  -H "Authorization: Bearer $TOKEN"
```

Pass the response's `nextCursor` as `cursor` to get the next page. Timestamps without an offset are read as UTC.

```bash
ADMIN_TOKEN=$(curl -s -X POST http://localhost:8080/api/v1/auth/token \
  -H 'Content-Type: application/json' \
  -d '{"userName":"admin","password":"<demo password>"}' | jq -r .accessToken)

curl -s http://localhost:8080/api/v1/reconciliation -H "Authorization: Bearer $ADMIN_TOKEN"
```

Amounts are `long` minor units, so `"balance": 100000` in EUR is 1,000.00.

## Outbound webhooks

Every active subscription gets `transfer.completed`, `deposit.succeeded` and `deposit.failed` as a JSON `POST` of `{"id", "type", "createdAt", "data"}`, with these headers:

- `Webhook-Id`: the event id. It's the same on every retry, and delivery is at least once, so dedupe on it.
- `Webhook-Attempt`: 1 for the first try.
- `Webhook-Timestamp` and `Webhook-Signature: v1=<hex>`: HMAC-SHA256 of `"{timestamp}.{raw body}"` with the subscription's secret, the same scheme as the provider webhooks in ADR 0007. Reject timestamps more than 5 minutes off.

We don't send `traceparent` to subscribers. `Webhook-Id` is the handle to correlate a delivery with us (ADR 0010).

```bash
curl -s -X POST http://localhost:8080/api/v1/webhook-subscriptions \
  -H "Authorization: Bearer $ADMIN_TOKEN" -H 'Content-Type: application/json' \
  -d '{"url":"https://hooks.example.com/payledger"}'
```

The response holds the signing secret, and it's the only time you see it. URLs must be https on a public host.

In compose the API seeds a subscription for FakeProvider's `/subscriber`, signed with `WEBHOOK_SUBSCRIBER_SECRET`. After a transfer or a deposit, this lists what it received, newest first, with the event id, attempt and whether the signature was valid:

```bash
curl -s http://localhost:8081/subscriber
```

Set `FAKEPROVIDER_SUBSCRIBER_FAILURE_RATE=1` in `.env` to watch the retries and the dead letter. Outside Docker, `appsettings.Development.json` allows http to `localhost` only.

## Observability

Compose runs the Aspire Dashboard, and the api, fakeprovider and web export traces, metrics and logs to it over OTLP. The UI only listens on `127.0.0.1:18888`. It uses a login token that it prints when it starts, so there is no password in the repo:

```bash
docker compose logs aspire-dashboard | grep login
```

Open the `http://localhost:18888/login?t=...` URL from that line. A new token is made every time the container starts. The dashboard's "Endpoint is unsecured" warning is expected: the OTLP port 18889 isn't published, so only services inside the compose network can reach it.

To find one transfer's trace, send it with a trace id you know:

```bash
TRACE_ID=$(openssl rand -hex 16)
curl -s -X POST http://localhost:8080/api/v1/transfers \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -H "Idempotency-Key: $(uuidgen)" -H "traceparent: 00-$TRACE_ID-$(openssl rand -hex 8)-01" \
  -d '{"sourceAccountId":"<your account id>","destinationAccountId":"<other account id>","amount":2500,"currency":"EUR"}'
echo $TRACE_ID
```

In **Traces**, search for that id. The trace shows the request, its SQL commands and the `payledger.event_id` of the `transfer.completed` event. A second later the dispatcher sends the webhook. Filter traces by that `payledger.event_id` to find the `webhook deliver` span, which links back to the request and has the HTTP call to fakeprovider under it. Any error response's `traceId` is the same id.

From the dashboard it's simpler: each action that calls the API (`transfer submit`, `load history`, `run reconciliation` and so on) starts a trace in `payledger-web`, and the API request sits under it. An error on a dashboard page shows that trace's id.

In **Metrics**, pick `payledger-api` and the `PayLedger.Api` meter:
- `transfers_total`, split by `outcome` (succeeded, insufficient_funds, conflict and so on). Idempotent replays aren't counted.
- `transfer_conflicts_total`: concurrency conflicts that a transfer retried or gave up on. Send a few transfers from one account at once to see it move.
- `outbox_pending`, split by `stage` (`message` and `delivery`). Set `FAKEPROVIDER_SUBSCRIBER_FAILURE_RATE=1` to watch deliveries pile up. Each instance counts the whole database every 15 seconds, so aggregate instances with max, not sum.
- `deposits_pending_overdue`: Pending deposits older than 5 minutes, which only the recovery worker can resolve. It's counted after every worker run, once a minute, so aggregate instances with max as well.

Telemetry never includes request or response bodies, headers, SQL parameters, Idempotency-Keys, passwords or subscriber URL paths. Outside compose nothing is exported unless `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

## Migrations

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/PayLedger.Infrastructure --startup-project src/PayLedger.Infrastructure --output-dir Persistence/Migrations
```

Adding a migration doesn't connect to a database. For commands that do, set `PAYLEDGER_DESIGN_CONNECTION` to a connection string.

## Deploy to Azure

This runs for a limited time only, on a free Azure account, so there is no live URL here. [docs/deploy.md](docs/deploy.md) is for what I record while it runs, and [docs/runbook.md](docs/runbook.md) says how to operate it.

Three Container Apps (only the dashboard is public), Azure SQL's free serverless database, a Key Vault and Log Analytics. Everything scales to zero, and the expected cost is 0.00 to 0.03 EUR a month. To run it on your own account, with the repository name in `infra/common.sh`, the registry in the Bicep files and `deploy.yml` changed to yours:

1. `az login`, `gh auth login`, then `infra/bootstrap.sh <alert-email> [region]`. It asks before each change and creates the identities, the vault with its secrets, a 1 EUR budget and the sign-in for GitHub. A free subscription may need another region than the default, `northeurope`: the script checks that the database can be created there before it creates anything, and stops if not. Mine needed `swedencentral`. Pass the same region on every run.
2. In GitHub, create the environment `azure` (deployments from main only, you as required reviewer) and set the three variables the script prints.
3. `infra/what-if.sh` shows what a deploy would create.
4. Push to main. When CI passes, the Deploy workflow builds the images and waits for your approval. Mine were public from the first push, so there was nothing to change. The first push of a new package can fail with `denied`: rerun the failed job, and the images that are already there are skipped.
5. Read the dashboard's address with the command in the runbook and sign in.

`infra/teardown.sh` deletes everything again. `infra/teardown.sh --dry-run` only lists it.

## Load testing

The load tests run in their own compose project (`plload-<phase>`), with ports on `127.0.0.1:38xxx` and their own `PayLedgerLoad` database, so they never touch the default stack. k6 runs from `grafana/k6:2.4.0` inside the compose network. Pick a throwaway demo password for the load-test database and keep it outside the repo; both phases of a comparison need the same one.

```bash
export LOADTEST_DEMO_PASSWORD='<throwaway password>'
loadtest/prepare.sh before                  # build, seed 1M history transactions, take the base backup
loadtest/run.sh before spread 1             # spread | hot | history; run number; add "diag" for plans and traces
loadtest/counters-summary.sh loadtest/results/before/spread-1
docker compose -p plload-before -f docker-compose.yml -f loadtest/compose.loadtest.yml \
  run --rm --no-deps -T k6 run --quiet -e PHASE=before report.js
loadtest/prepare.sh after before            # a second phase on the same data, after a change
```

Each run restores the base backup, warms up for 30 s, then measures 60 s at 50 VUs and calls reconciliation. Results go to `loadtest/results/` (gitignored). Method, numbers and findings are in [docs/performance.md](docs/performance.md). CI only runs each script once with one VU, to catch a script that no longer matches the API.

## Tests

```bash
dotnet test
```

Integration tests start SQL Server with Testcontainers, so Docker must be running. SQL Server sometimes crashes while it starts, so a collection tries up to 3 containers ([postmortem](docs/postmortems/2026-12-12-sql-server-crash-in-ci.md)). The dashboard tests (`tests/PayLedger.Web.Tests`: unit, bUnit, and WebApplicationFactory against a WireMock stand-in for the API) don't need Docker.
