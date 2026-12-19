# 0018: Retrying dropped connections

## Status

Accepted. Amended by 0022.

## Context

Azure SQL drops connections when it moves a database, and a paused database refuses its first logins with error 40613 for about a minute. EF Core's retrying strategy handles both, but it refuses transactions that the code opens itself. When I turned it on without other changes, 62 of 284 integration tests failed, in the four places that do that: the provider webhook, the outbox expansion, reconciliation and deleting a subscription.

## Decision

`EnableRetryOnFailure` is on in every environment. Only the number of retries and the longest wait come from config. With a switch, the tests could pass in a mode that Azure doesn't use.

Each of those transactions runs inside the strategy, and each run starts with an empty change tracker. `OptimisticRetry` runs its whole conflict loop inside one strategy call and counts conflicts outside it, so a dropped connection doesn't give a transfer five new attempts. The limits add up: 5 conflicts and 6 connection retries, so a transfer's work runs at most 11 times.

EF also retries deadlocks (1205), and `EnableRetryOnFailure` can't leave them out. Inside `OptimisticRetry` that doesn't matter: it catches a deadlock before EF's strategy sees it and counts it as a conflict. Everywhere else, such as taking a claim or expanding the outbox, EF's strategy is the only layer and retries it up to 6 times. A custom strategy without 1205 lost, because those places would then fail on their first deadlock.

When the commit went through but its answer was lost, the work runs again and has to notice. A transfer or deposit finds its own claim completed and returns the stored response. A claim finds its own token and goes on. The webhook finds its event, and the outbox finds its messages processed.

Retrying only connection opening lost because a commit can lose its answer too. Leaving all retries to the client lost because the first visit after every pause would fail.

## Consequences

- The defaults wait about 86 seconds for a paused database (EF adds 5 to each wait for 40613). The measured resume times go to `docs/deploy.md`. The wait has to stay at least 1.5 times the slowest one.
- If the retries outlast the 30 second lease, another request can take the claim. The claim token then stops the old one, so money still moves once. A database that stays away gives 503 `database-unavailable`.
- Creating an account or a subscription has no key. If its commit's answer is lost, the retry hits the same id and the client gets a 500 although it was saved.
