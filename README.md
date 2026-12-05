# PayLedger

PayLedger is a payments and ledger backend built with .NET 10, ASP.NET Core and SQL Server. It keeps a double-entry ledger with demo JWT auth, an accounts API, transfers between accounts that share a currency, card deposits through a fake external processor with signed webhooks, paged transaction history, an Admin reconciliation check, and signed outbound webhooks sent through a transactional outbox. Each transfer runs in one database transaction, uses optimistic concurrency with a bounded retry, and takes an `Idempotency-Key` so a retried request doesn't move money twice. Deposits use the deposit id as the processor's idempotency key, so a retry or a timeout can't charge a card twice. It's built in steps; the Roadmap below lists what's done and what comes next.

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

## Roadmap

- [x] Step 0, skeleton: solution layout, health checks, Docker Compose and CI.
- [x] Step 1, ledger domain: accounts, transactions and entries, EF Core migrations and seed data.
- [x] Step 2, accounts API: demo JWT auth, account endpoints and per-user authorization.
- [x] Step 3, transfers: double-entry transfers, optimistic concurrency, idempotency keys and rate limiting.
- [x] Step 4, history and reconciliation: paged transaction history and an Admin check that balances match entries.
- [x] Step 5, deposits: a fake card processor, a resilient HTTP client and signed inbound webhooks.
- [x] Step 6, outbox: outbound webhooks written in the same transaction and sent by a background dispatcher with retries.
- [ ] Step 7, observability: OpenTelemetry traces, metrics and structured logs in the Aspire Dashboard.
- [ ] Step 8, dashboard: a Blazor app for accounts, history, transfers and reconciliation.
- [ ] Step 9, load test: k6 scripts and one optimization with p50, p95 and RPS before and after.
- [ ] Step 10, Azure: Bicep for Container Apps and Azure SQL, deployed from GitHub Actions with OIDC.
- [ ] Step 11, docs: architecture diagram, screenshots and links to the design docs.

Design docs: [ADRs](docs/adr/), [failure modes](docs/failure-modes.md), [postmortems](docs/postmortems/) and [problem types](docs/problems.md).

## Running locally

Prerequisites: .NET 10 SDK and Docker.

```bash
cp .env.example .env        # then set MSSQL_SA_PASSWORD, JWT_SIGNING_KEY, DEMO_USER_PASSWORD, PROVIDER_WEBHOOK_SECRET and WEBHOOK_SUBSCRIBER_SECRET
docker compose up -d --build
curl http://localhost:8080/health/ready
```

API docs (Development): http://localhost:8080/scalar/v1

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

A deposit answers 202 with status `Pending`. About 2 seconds later FakeProvider calls the webhook, and the GET shows `Succeeded`, or `Failed` for the 10% of charges it declines. Set `FAKEPROVIDER_FAILURE_RATE=1` in `.env` to see the 503 when the provider is down.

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

## Migrations

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/PayLedger.Infrastructure --startup-project src/PayLedger.Infrastructure --output-dir Persistence/Migrations
```

Adding a migration doesn't connect to a database. For commands that do, set `PAYLEDGER_DESIGN_CONNECTION` to a connection string.

## Tests

```bash
dotnet test
```

Integration tests start SQL Server with Testcontainers, so Docker must be running.
