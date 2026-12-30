# 0003: PostgreSQL owns the work, RabbitMQ only announces it

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

Batches must survive crashes, duplicate messages, and a broker outage. If the queue held the only copy of the work, losing or repeating a message would change what is migrated.

## Decision

- Store batches, leases, attempts, and results in PostgreSQL.
- A worker claims a batch with `FOR UPDATE SKIP LOCKED`, a lease, and a counter that grows with each claim.
- A message only says that work may exist. A periodic sweep finds work whose message was lost.

## Advantages

- Losing, repeating, or reordering messages changes speed, not results.
- Pause, cancel, and progress are ordinary queries.
- A worker that lost its lease cannot record results, because its counter is old.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Work inside RabbitMQ messages | Less load on the database, and faster delivery | State is split between two systems, and a duplicate message needs separate protection |
| PostgreSQL only, without a broker | One system less | Honestly sufficient for this load. We keep the broker because announcing work, outages, and duplicates are part of what the project demonstrates |
| Temporal or another workflow engine | Durable workflows are ready-made | Hides the crash handling that this project should show, and adds a large dependency |

Costs that we accept:

- Polling adds a small constant load.
- PostgreSQL limits the claim rate. This is measured in slice 9.

## How we check it

Failure tests P3, P4, P7, and P10.

## Reconsider when

Claiming batches becomes the measured bottleneck.
