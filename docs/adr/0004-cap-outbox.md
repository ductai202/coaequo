# 0004: CAP for messages and the outbox

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

A state change and its message must not drift apart: no message for a rolled-back change, and no change without a message.

## Decision

- Use CAP with its PostgreSQL storage and RabbitMQ transport.
- Publish inside the same transaction as the state change.
- Keep handlers thin: they wake a claim loop and return.

## Advantages

- The outbox, retries, and storage are ready, under the MIT license.
- Version 10 supports .NET 10.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| MassTransit 9 | Richer features and a larger community | Needs a commercial license since version 9 |
| MassTransit 8 | Free and well known | Only receives maintenance |
| RabbitMQ client with our own outbox | Full control and no dependency | Rebuilds something that exists. ADR 0003 already keeps correctness out of the messaging library |

Costs that we accept:

- CAP brings its own tables and dashboard, which must stay private.
- A second transport would be tied to what CAP supports.

## How we check it

Kill the process between commit and publish: the message must still arrive.

## Reconsider when

CAP blocks a needed feature or is no longer maintained.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
The implemented `DurableWorkSignal.PublishAndCommitAsync` attaches a CAP PostgreSQL transaction to the scoped database transaction, publishes the work-kind signal, and commits. A durable work-discovery hint and ledger remain readable independently of CAP; local/test configuration may disable the acceleration entirely. This refines the historical wording: not every state transition needs a message, and notification availability is not a correctness precondition. CAP removes custom outbox bookkeeping; a small own transactional outbox offers control but would need retry/backoff/retention/duplicate-delivery tests; no broker with PG sweeps is simpler and sufficient if notification latency/outage demonstration is not required. Keep CAP as a redundant acceleration path, not the workflow authority.

**Costs and failure limits.** Commit-before-delivery, broker restart, retry storms, duplicate/reorder and poison notification are expected. No message should carry tenant records, credentials, authorization grants or target payloads. Consumers wake bounded scoped work, never infer permission from messages. CAP schema migrations, storage retention, metrics and dashboard access are additional dependencies; an unavailable broker cannot be used as a reason to release unresolved target ownership. [ADR 0003](0003-work-in-postgresql.md) and [ADR 0041](0041-scoped-work-admission.md) govern degraded behavior. Package or license comparisons in the original decision are historical; verify current versions/licenses before substituting a transport.

**Evidence and gate.** [S01 local proof](../runbooks/slice1-verification.md) includes the actual broker-degraded import and restart duplicate-signal case with durable hint and outbox; this is not proof that every failure point in CAP is handled or that delivery is exactly once. S09 should exercise commit-then-process death, duplicate/lost signal, outage during deployment, storage growth/lag and reprocessing under bounded admission; distinguish broker health from database readiness and maintain private diagnostics. Reconsider CAP only on measured operational burden, unsupported version, licensing incompatibility, or insufficient transaction integration; compare a minimal PG outbox/sweep alternative using equivalent fault tests.
