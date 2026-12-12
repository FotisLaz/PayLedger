# 0015: Secrets and identity in Azure

## Status

Accepted

## Context

In Azure the apps need four secrets (JWT key, provider webhook secret, subscriber secret, demo password), access to SQL, and images. GitHub Actions needs access to Azure. The repo, its workflow logs and its packages are public. I looked at secrets in GitHub, plain Container Apps secrets, and Key Vault references. For SQL: a password or Entra sign-in.

## Decision

Key Vault references, read with managed identities. `infra/bootstrap.sh` makes each secret from 48 random bytes and never prints it. `payledger-api`, `payledger-fakeprovider`, `payledger-migrate` and `payledger-smoke` each have an identity of their own that can read only the secrets it needs. The Web app has no secret and no identity.

SQL accepts Entra sign-in only, so no SQL password exists. The migrate identity is the server's admin. The API's identity is a database user with `db_datareader` and `db_datawriter`. The migrate job creates it with `WITH SID = <client id>, TYPE = E`, which skips the Entra lookup, so the SQL server needs no directory role.

GitHub signs in with OIDC. Azure accepts only a token whose subject is this repository's `azure` environment, which deploys from main and waits for my approval. That identity is Contributor on one resource group. It can't assign roles, and it can't switch the vault back to access policies, because [that needs the right to assign roles](https://learn.microsoft.com/en-us/azure/key-vault/general/rbac-guide).

That doesn't keep the secrets from it. It deploys the code that runs as the api and migrate identities, so a deploy can read their secrets and change the database. What really limits the workflow is that only a run on main that I approved can sign in. So I have to read what I approve.

GitHub secrets lost because every redeploy would carry the values through a runner. Plain Container Apps secrets lost for the same reason, although they're free: Key Vault costs up to 0.03 EUR a month here. A private endpoint for SQL lost because it costs money every month, so the SQL firewall lets in any Azure service.

## Consequences

- Any Azure tenant can reach the SQL login, but only our two identities get in. I have no access either, unless I make myself admin for a while (runbook).
- Azure doesn't check the client id in `CREATE USER`. A wrong one makes a user nobody can sign in as, and the smoke run has to notice. A new secret version needs a restart of the apps that use it. The runbook has the order for each one.
- Tenant, subscription and client ids are GitHub variables. The deploy job masks them in its first step, but GitHub prints a step's inputs before it runs, so that step shows them once in the public log. They identify, they don't grant access.
