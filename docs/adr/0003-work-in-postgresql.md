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

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
PostgreSQL is authoritative for an approved plan, item, lease epoch, effect, attempt and durable wake hint; the broker's payload is only a work-kind notification. A queue-only consumer with business items in messages would move throughput away from DB but require a second durable deduplication/authorization ledger and recovery model; pure PG polling would reduce dependencies and remains a viable fallback; an external workflow engine could supply durable orchestration but would still need the same target intent, independent approval and uncertainty proof. Keep the local ledger because exactly which records may be sent and what already happened must be externally inspectable independently of signal delivery.

**Costs and failure limits.** The local lease fences stale ledger writes, not a delayed network request. An expired worker can still commit remotely: [ADR 0040](0040-target-effect-arbitration.md) retains one unresolved owner per physical destination/entity/canonical identity, and weak evidence remains Unknown. A tenant-wide long queue must not consume all workers: [ADR 0041](0041-scoped-work-admission.md) requires metadata-only discovery, fresh tenant transaction, bounded pools/admission and fair scheduling. The current implementation uses bounded hint scanning in `WorkScheduler`, explicit transaction context in `Store`, and plan/item/slot claims in Execution. PostgreSQL outage stops new safe claims; broker outage only degrades acceleration when PG is healthy. Frequent polls and hot-row/slot locking have a measurable DB cost.

**Evidence and gate.** [S01 evidence](../runbooks/slice1-verification.md) records a real RabbitMQ interruption: API degraded but available, one durable hint and CAP outbox record, import completed via scoped sweep, repeated post-restart signals did not replay import. Cross-plan, lease/recovery and two-tenant admission tests passed in the recorded native suite. 10k synthetic full execution applied/matched 9,696 (~15.45 applied/s observed), which is not a queue-capacity SLA. S02 typed dependency-aware scheduling, unknown recovery and shared quotas must be re-proved; T04–06 unrun at this review. S09 must measure max-oldest-ready age, drain, DB lock waits, CPU/pool utilization and latency for independent tenants with 1/2/4 workers before scaling claims or adding Redis/workflow infrastructure. Reconsider PG-only wakeups if CAP adds operational burden without measured benefits; reconsider partitioning only with sustained contention evidence.
