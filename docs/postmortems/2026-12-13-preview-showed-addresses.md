# The deploy preview showed addresses in the public log

## What happened

The logs of this repo are public, and the deploy keeps the dashboard's address out of them, because a bot that finds it can keep the Web app awake. In the first deploy that went through (run 49140576838), the step "Preview the platform" printed enough to work the address out:

- the internal addresses of the API and the FakeProvider, which share their domain with the dashboard
- the addresses of the SQL server and the key vault
- the client ids of the api and migrate identities

My search of both deploy logs found no password, token or telemetry key. The API and the FakeProvider can't be reached from outside, and the ids grant no access. I found it when I read the log after the deploy. I don't know if anyone else opened it before that.

## Root cause

`az deployment group what-if` prints the properties of resources that already exist and would change. The two jobs have those addresses and ids in their environment variables.

The run before it (49129055853) didn't show them, because the jobs didn't exist yet. I had thought about existing resources, but only about the telemetry key, which the step masked. The only other address I masked was the dashboard's, in its smoke test.

## Fix

Both previews in `deploy.yml` run with `--result-format ResourceIdOnly`. They list the resources and no properties. Masking each value lost, because the next new property would need someone to think of it. The step no longer looks up the telemetry key to mask it, because the preview can't print it any more.

I ran both previews with the new option against the real deployment. They printed resource names only.

The trade-off: the log no longer shows what changes inside a resource. `infra/what-if.sh` still does, and it runs on my machine.

I deleted the logs of both runs.

Then I checked what the deploy's scripts print when they fail, which had not happened yet. Two more would have shown a host:

- `api-smoke.sh` and `check-web-assets.sh` let `curl` print its own error, and that names the host. They now print only curl's exit code and the path, and so does `web-smoke.sh`.
- `run-job.sh` copies the job's output. When the migrate job can't reach the database, EF Core names the SQL server. Host names of Container Apps, Azure SQL and Key Vault now become `<host>`.

## Prevention

- A comment above the previews says why they are short.
- Resource names are still in the log. The SQL server and the key vault have theirs in their address. Both need a sign-in with Entra, and neither leads to the dashboard.
- I ran each script against a host that doesn't exist, and searched the output for it. That isn't part of CI.
- After the next deploy I search its log for the environment's domain before I call it done.
