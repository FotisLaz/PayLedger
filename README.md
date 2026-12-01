# PayLedger

PayLedger is a payments and ledger backend built with .NET 10, ASP.NET Core and SQL Server. It keeps a double-entry ledger with idempotent money movement, optimistic concurrency, an outbox for reliable webhooks, and reconciliation that proves balances match entries. The goals are correct behaviour under failure and performance that is measured, not assumed.

## Features

- Health endpoints: `/health/live` and `/health/ready` (checks SQL Server).
- Double-entry ledger domain: accounts, transactions and entries, with amounts stored as `long` minor units per currency.
- Ledger invariants enforced in code (at least two entries, sum to zero, one currency, no overdraft past the limit) and by SQL check constraints.
- Append-only ledger entries and a `rowversion` concurrency token on accounts.
- EF Core migrations applied on startup in Docker and Development, with seeded demo accounts.

## Running locally

Prerequisites: .NET 10 SDK and Docker.

```bash
cp .env.example .env        # then set MSSQL_SA_PASSWORD
docker compose up -d --build
curl http://localhost:8080/health/ready
```

API docs (Development): http://localhost:8080/scalar/v1

To run the API outside Docker against the compose SQL Server:

```bash
dotnet user-secrets set "Database:ConnectionString" "Server=localhost,1433;Database=PayLedger;User Id=sa;Password=<password>;TrustServerCertificate=True" --project src/PayLedger.Api
dotnet run --project src/PayLedger.Api
```

In Development the API applies migrations and seeds demo accounts on startup (`Database:ApplyMigrationsOnStartup` and `Database:SeedDemoData`).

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
