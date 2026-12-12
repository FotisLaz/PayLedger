# 0017: Migrations and deployment

## Status

Accepted

## Context

Locally the API applies its migrations when it starts. In Azure that would give the API's identity the right to change the schema, and a failed migration would look like an app that won't start. I also had to decide when to deploy, and how to know that what runs is what CI tested.

## Decision

A Container Apps job runs the API image with the argument `migrate` before each deploy. It applies the migrations, creates the API's database user, and brings the demo users and the subscriber up to date. The API does no database work at startup in Azure. An EF bundle on the GitHub runner lost because each run would have to open the SQL firewall for the runner's address.

`MigrateAsync` creates a missing database, and on Azure that would be a paid one without the free offer. So the command opens a connection first and fails if the database isn't there.

`deploy.yml` starts when CI succeeds for a push to main, and deploys that commit. Images carry the commit sha as their only tag, there is no `latest`, and a tag that exists is never built again. A rollback is the same workflow with an older sha.

Deploying directly on push lost because it wouldn't wait for CI. Pushing the images from CI lost because it would give every CI run write access to the packages.

## Consequences

- A deploy starts only after CI ends. CI tested the commit but not the exact image: the deploy builds again, and the base image could be newer by then. It checks the Web image's assets before the push, and the .NET runtime of the running images at the end.
- The old version runs while migrations apply, and a rollback doesn't undo them. So a migration has to work with the version before it. New indexes on existing tables are built with `ONLINE = ON`; `OnlineIndexTests` fails otherwise.
- The deploy prints each job's output with `az containerapp job logs show`. Only the `containerapp` extension has that command, and it has no stable version. So its version is pinned, it lives in a folder of its own, and every other command is the stable one built into `az`. If the extension breaks, a deploy loses the job output or stops before it changes anything.
- The environment needs API version `2026-07-01`, the first stable one with the OpenTelemetry agent. Microsoft's page still calls the agent a preview, so it can change. Losing it would cost traces, not payments.
- A failed smoke run doesn't roll back by itself. The run prints the command with the last good sha.
