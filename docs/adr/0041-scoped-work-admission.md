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
