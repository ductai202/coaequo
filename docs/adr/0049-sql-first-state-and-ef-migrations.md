# 0049: SQL-first state transitions, EF Core for migration history

- Status: Accepted (owner selected A on 2026-12-31)
- Date: 2026-12-31
- Needed in: Slice 2 and subsequent slices
- Refines: [0005](0005-ef-core-and-sql.md), preserving its original 2026-12-27 record; RLS requirements in [0008](0008-tenant-isolation.md) remain.

## Context and decision drivers

ADR0005 originally proposed EF Core aggregate tracking and concurrency checks, plus explicit SQL for hot paths. Actual shipped Slice 1 instead applies embedded ordered SQL using EF Core migration wrappers and predominantly implements stateful commands through scoped Dapper/Npgsql and explicit SQL transactions. The database is the authority for leases, approval membership, cross-plan identity ownership, immutable effects and tenant isolation. These require precise lock order, row-version CAS, composite scope constraints, append-only history, and one transaction for local state and outbox. COPY and SKIP LOCKED already require explicit database features. Incremental Slice 2 must not change proven concurrency semantics merely to match historical ORM wording.

## Alternatives and trade-offs

| Alternative | What it improves | Costs and risk |
| --- | --- | --- |
| A. SQL-first state transitions plus EF Core migrations (selected) | Inspectable SQL, precise locking and atomic scoped CAS, shared transaction, explicit bulk and claim operations; preserves current tested behavior and migration history. | More explicit query/DTO mapping, version predicates and tenant scoping; manually review parameterization, transaction boundaries, query plans, schema drift and maintenance. SQL-first is not intrinsically faster or safer without evidence. |
| B. EF Core tracked aggregates for ordinary CRUD, SQL for execution | Simplifies simple object graph changes and unit of work; potentially less repetitive mapping for well-isolated CRUD. | Two state engines and tracking lifetimes; must ensure the same connection/transaction, lock order, version predicates, RLS context, and no stale tracked flush over raw CAS. Introduce only where measured maintenance benefit justifies proving equivalence. |
| C. Refactor existing aggregate/state commands to EF Core tracking now | Uniform aggregate persistence for many commands, fewer explicit mapping fragments. | High regression risk across previously tested lease/approval/effect transitions, concurrency and provenance; still needs SQL for bulk/claims/PG operators. No demonstrated benefit justifies a rewrite now. |
| SQL-first with a different migration runner | Removes EF migration dependency. | Discards the existing version/readiness/upgrade tooling and requires proof of migration history equivalence; unrelated to current need. |

## Decision and rationale

Retain EF Core for ordered database migration registration/history/readiness and embedded SQL scripts. Use scoped, parameterized Dapper/Npgsql SQL for application state transitions, immutable evidence reads, reports, batch claims and bulk operations. Keep business validation and domain rules in C# where appropriate; this is a persistence choice, not permission to implement hidden business policy in ad hoc queries. Use the existing DbContext migration role and one scoped runtime connection/transaction for related commands and tenant setting, not implicit ORM tracking. Use explicit row version / expectedVersion CAS, bounded query/pagination, documented lock order, database invariants and deterministic receipt/digest checks. Only specialized migration owner applies schema; do not alter previously applied history. See [0048](0048-staged-multi-entity-migrations.md) for validation/approval/dispatch stages.

Why now: the selected approach reflects shipped and measured code, gives reviewable control over critical lock and tenant behavior, and avoids re-verifying a large unrelated rewrite. Do not introduce an additional data-access authority or blanket prohibition on EF tracking forever. A future simple module may justify B only through a separately reviewed ADR and evidence, not by bypassing scoped persistence/transaction rules.

## Failure handling and rollback

Missing tenant context, foreign tenant keys, stale expectedVersion, incompatible schema or ambiguous evidence must fail closed. Constraints and immutable history are authoritative; do not rely on an ORM object or untrusted manifest self-hash. Guard lock order and concurrent changes with actual database isolation/barrier tests, parameterized SQL and current authorization. A command failure rolls back its local transaction, not remote effects; uncertain external writes stay in their original ownership/approval lineage and reconcile by proof. Review migration history and preserve rollback/forward correction/recovery quarantine; never silently edit a deployed migration. Monitor contention, timeout, row counts, query latency and migration readiness without leaking learner contents. Repeated SQL defects should prompt review of narrow reusable repository/command primitives before considering a broad ORM refactor.

## Evidence and verification

[S01 verification](../runbooks/slice1-verification.md) records shipped synthetic tests and hosted CI; focused measured 100k source import/profile was 113.87 s and sampled test-worker peak 148,213,760 bytes, not a whole-system memory/dispatch benchmark, and not an EF-vs-SQL performance comparison. Full synthetic learner run/reconciliation is separately recorded there. S02 [verification](../runbooks/slice2-verification.md) records 010–014 scoped upgrade, typed mapping, policy and revocation races and legacy preservation; 014-B validation integrity corrections are unfinished at this decision. No claim that every SQL path or later production stage is proven.

Require per-slice real PostgreSQL tenant scope/raw-role negative tests, stale version and lock-order concurrency, transaction/outbox/fencing and historical preservation, populated upgrade + fresh parity, and bounded benchmark with comparable workload for performance claims. Independent review verifies scope and exact guards; app-layer type checks alone do not prove DB state.

## Reconsider when

A defined ordinary CRUD module has measured repetition, defect incidence or maintenance effort that EF tracking would reduce, or query complexity/maintenance makes SQL-first materially worse. Propose a scoped comparison; prove same tenant/RLS constraints, CAS, transaction boundaries, lock-order/no lost update and migration history plus equivalent workload latency/memory. Ask owner before adopting tracking in a new material persistence boundary. Do not refactor merely for stylistic uniformity.
