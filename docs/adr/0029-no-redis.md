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
