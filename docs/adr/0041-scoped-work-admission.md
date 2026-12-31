# 0041: Metadata-only work discovery and bounded fair admission

- Status: Proposed refinement; owner approved review correction, detailed plan awaiting implementation authorization.
- Date: 2026-12-30
- Needed in: slices 1, 3, 9.

## Context and decision
Refine ADR 0003/0008: partition roles and health dependencies; broker outage is degraded notifications when DB is healthy; scoped reads/control and bounded admitted work recover via sweeps. Use metadata-only discovery, tenant-scoped transaction and nonowner row policies, shared durable quotas and fair tenant scheduler, bounded pools/queues with measured budgets. See [contract section 2](../production-safety-contract.md#2-scoped-discovery-and-bounded-work).

## Alternatives and trade-offs
Global BYPASSRLS creates needless scope; per-tenant queues/services multiply resources; Redis introduces coordination not yet justified. PG metadata projection + bounded fair claims is modest and testable but consumes DB resources/transactions. Block excess workload distinctly from uncertainty; do not release effect ownership on scheduling timeout.

## Tests and reconsideration
P64-P66/T38-T39: broker outage and restart, pooled tenant scope isolation, two-tenant saturation with measured queue age/drain and 1/2/4 workers. Reconsider DB contention based on measurements, not speculative tenant size.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** Broker-as-truth loses durable work when signals lost; global BYPASSRLS discovery exposes payload. Per-tenant queues/services isolate some load but increase infrastructure; Redis adds another coordination boundary. Metadata-only bounded discovery + transaction-scoped RLS + durable shared slots offers one source of truth and explicit fair progress; consumes DB transactions and needs pool/queue budgets. Healthy DB with failed broker is degraded notification, not core failure.

**Failure modes and proof.** Lost/duplicate broker wakeup, stale hints, exhausted tenant/target/global limits, blocked head, pooled connection/restart: sweep durable jobs, scope each transaction, prevent duplicate, preserve Unknown ownership. DB/schema down fails closed. **Observed:** [verification](../runbooks/slice1-verification.md) actual RabbitMQ outage with durable outbox/hint, import completed by sweep and no repeat after restart, `DegradedWorkAdmissionTests` and `TenantFairAdmissionTests` small fairness/slots. No sustained no-starvation or cluster capacity proof. Measure tenant B wait under A backlog, oldest-ready, state counts, p95/control sample count, drain; per-tenant details scoped not metric labels. S09-T07 1/2/4 workers benchmark after baseline. **Revisit:** Measured contention/starvation prompts index/scheduler tuning before extra coordination service; no inferred quotas/SLA from single 100k.
