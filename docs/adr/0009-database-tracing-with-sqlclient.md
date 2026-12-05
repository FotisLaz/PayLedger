# 0009: Database tracing with SqlClient

## Status

Accepted

## Context

Step 7 asks for EF Core traces and metrics. A trace of a transfer is only useful if it shows the SQL it ran and how long each command took. The data model holds things that must never reach a trace: Idempotency-Keys, account names and the parameters of every write. I looked at four options: the `OpenTelemetry.Instrumentation.EntityFrameworkCore` package, the `OpenTelemetry.Instrumentation.SqlClient` package, both together, or no database spans at all and only EF Core's built-in metrics.

## Decision

I trace database commands with `OpenTelemetry.Instrumentation.SqlClient` 1.21.0, and I take EF Core metrics from EF's built-in `Microsoft.EntityFrameworkCore` meter, which needs no package. Query parameters, exception recording and the CONTEXT_INFO trace propagation all stay off, which are their defaults. `db.query.text` is sanitized by the instrumentation, and EF Core sends values as parameters anyway. A command only gets a span when a span is already current. Without that rule, the outbox dispatcher's poll would make a new root trace every second.

The EF Core package lost because it only exists as a prerelease (1.21.0-beta.2), and I don't want a beta in a payments service. Using both packages lost because it gives two spans for every command. Metrics only lost because a slow request would show no SQL to explain it.

## Consequences

- Spans are per SQL command, not per EF operation, so one `SaveChanges` with a batch shows as one command span.
- Background work, such as the outbox count or reconciliation, has no database spans unless it starts a span of its own on purpose.
- SQL that doesn't go through EF is traced the same way, as long as it runs under a span. The health check's query isn't, because /health/* has no span.
- If the EF Core package goes stable, switching only touches the telemetry setup, the span filter and the secrets test.