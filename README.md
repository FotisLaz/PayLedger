# PayLedger

PayLedger is a payments and ledger backend built with .NET 10, ASP.NET Core and SQL Server. It keeps a double-entry ledger with idempotent money movement, optimistic concurrency, an outbox for reliable webhooks, and reconciliation that proves balances match entries. The goals are correct behaviour under failure and performance that is measured, not assumed.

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
- Rate limiting: transfers per user and `POST /api/v1/auth/token` per IP, answered with 429 ProblemDetails and `Retry-After`.
- READ_COMMITTED_SNAPSHOT on the database, so reads don't block transfers.

## Running locally

Prerequisites: .NET 10 SDK and Docker.

```bash
cp .env.example .env        # then set MSSQL_SA_PASSWORD, JWT_SIGNING_KEY and DEMO_USER_PASSWORD
docker compose up -d --build
curl http://localhost:8080/health/ready
```

API docs (Development): http://localhost:8080/scalar/v1

To run the API outside Docker against the compose SQL Server:

```bash
dotnet user-secrets set "Database:ConnectionString" "Server=localhost,1433;Database=PayLedger;User Id=sa;Password=<password>;TrustServerCertificate=True" --project src/PayLedger.Api
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 48)" --project src/PayLedger.Api
dotnet user-secrets set "Database:DemoUserPassword" "<demo password>" --project src/PayLedger.Api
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

Amounts are `long` minor units, so `"balance": 100000` in EUR is 1,000.00.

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
