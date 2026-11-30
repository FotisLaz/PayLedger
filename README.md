# PayLedger

PayLedger is a payments and ledger backend built with .NET 10, ASP.NET Core and SQL Server. It keeps a double-entry ledger with idempotent money movement, optimistic concurrency, an outbox for reliable webhooks, and reconciliation that proves balances match entries. The goals are correct behaviour under failure and performance that is measured, not assumed.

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
dotnet user-secrets set "Database:ConnectionString" "Server=localhost,1433;Database=master;User Id=sa;Password=<password>;TrustServerCertificate=True" --project src/PayLedger.Api
dotnet run --project src/PayLedger.Api
```

## Tests

```bash
dotnet test
```

Integration tests start SQL Server with Testcontainers, so Docker must be running.
