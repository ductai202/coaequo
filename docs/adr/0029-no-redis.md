# 0029: No Redis for now

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 9

## Context

Redis is a common part of such systems, for caches, locks, and limits.

## Decision

- Use PostgreSQL for leases, budgets, and sessions, and memory for small caches.
- Store cached model answers in PostgreSQL.
- Add Redis only for a measured problem.

## Advantages

- One system less to run, secure, and lose.
- No failure mode in which a lock and its data disagree.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Redis from the start | Faster caches and limits | AI calls take seconds, so a few milliseconds change nothing |
| Distributed locks in Redis | Simple to use | Leases in PostgreSQL sit in the same transaction as the work |

Costs that we accept:

- PostgreSQL carries more load.

## How we check it

Load tests in slice 9 name the slowest part.

## Reconsider when

Sessions, budgets, or cache reads appear as the bottleneck.

## Retrospective review (2026-12-31; explanatory, not a new decision)

PostgreSQL already owns durable plan/identity, sessions and transactional audit. A Redis lease before database mutation adds an ordering/failure boundary: expiry alone cannot fence remote sender. Redis may improve hot cache/counter latency, but this benefit is not demonstrated. In-memory state is disposable, never durable approval, authorization, reserve or owner.

Candidate cache refined by [0034](0034-scoped-cache.md): direct exact candidates with complete version/scope and revalidation; gateway local response cache off per [0044](0044-vectigal-control-ownership.md); semantic retrieval seed off unless measured. Eviction/loss may cost time but cannot change authorization, settlement or effects. [0042](0042-recovery-quarantine.md) recovery/backup gates still apply.

**Trial:** real session/budget/queue/cache contention under current PG indexes/pools, hot/cold tenants and concurrent delivery; p50/p95, queue lag, lock contention, DB CPU/I/O/RSS. Prototype Redis only if named bottleneck measured; test eviction/outage/stale epoch/failover, zero duplicate budget reserve/owner. **Observed:** S01 bounded local row-workflow/resource samples, not Redis or AI cache comparison. S09 NOT RUN. Reconsider only measured bottleneck plus reviewed consistency/operations design, not technology checklist.
