# 0005: EF Core for state, plain SQL for bulk work

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

The system has rich objects with rules, and also imports of 100,000 rows, batch claims, and hybrid search.

## Decision

- Use EF Core for aggregates, concurrency checks, and database migrations.
- Use Npgsql `COPY` for imports, and Dapper for claims, retrieval, and reports.
- Both use the same connection and transaction when one operation needs both.

## Advantages

- Business code stays readable, and conflicts are detected by a version column.
- Hot paths use exactly the SQL that was measured.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| EF Core everywhere | One way to do things | `SKIP LOCKED`, `COPY`, and rank fusion need raw SQL anyway |
| Dapper everywhere | Full control | Change tracking, migrations, and version checks would be written by hand |

Costs that we accept:

- Two styles. The rule is simple: one aggregate through EF Core, many rows through SQL.
- Raw SQL must set the tenant itself. ADR 0008 adds a second defence.

## How we check it

Import benchmark with bounded memory in slice 1.

## Reconsider when

Maintaining both styles causes repeated defects.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
The delivered S01 implementation uses EF Core to track and apply ordered embedded SQL migrations, but most state transitions use scoped Npgsql/Dapper queries and explicit CAS/transactional SQL, not EF-tracked aggregates. The claim/import/effect/approval path needs concrete locks, immutable receipts, row-level security context and bulk operations; explicit SQL gives inspectable invariants. The source component test measured 100k import/profile rows in 113.87s with a sampled test-worker peak of 148,213,760 B ([S01 evidence](../runbooks/slice1-verification.md)); it excludes DB/object memory and dispatch. EF-owned aggregates may simplify ordinary CRUD but add change-tracking and concurrency semantics that must coordinate with the same lock/transaction path. EF-only would still need SQL for COPY, SKIP LOCKED and scoped guards. Dapper-only migration tooling would remove an ORM dependency but loses the existing ordered EF migration/readiness proof.

**Costs and failure limits.** Multiple SQL paths mean parameterization, exact schema compatibility and tenant context must be reviewed; version checks cannot be inferred from an ORM. Each scoped transaction uses the same connection and transaction, no unscoped pool access; constraints and append-only receipts are authoritative. Later schema changes must preserve historical hashes/IDs and source provenance; do not edit deployed migration scripts. [S02 T01–03](../runbooks/slice2-verification.md) has real 010→011, 011→012 and 012→013 focused verification; the full populated 010→014 upgrade and fresh-equivalence gate is pending, not certified by the earlier import benchmark.

**Owner decision pending (implementation/documentation alignment, not a request to refactor now).** The original wording says EF Core for aggregate state, whereas the current application is intentionally SQL-first for these commands. Options: (A) formally retain EF migrations + Dapper/Npgsql explicit state CAS, preserving measured code and update the decision in a follow-up ADR; (B) add EF-tracked aggregates selectively when a measured maintainability problem occurs, coordinating the same SQL guards; (C) refactor existing state transitions to EF now at substantial re-verification and lock/behavior risk. Recommend A, with B available if evidence warrants; avoid C without a specific problem. Until owner approval preserve the historical decision and actual implementation distinction. Reconsider when repeated SQL duplication/defects or change-tracking benefits are demonstrated, and require known-bad concurrency/tenant tests plus equivalent performance and migration proof before changing persistence style.

**Resolution of the retrospective question (2026-12-31):** Owner selected A. [ADR0049](0049-sql-first-state-and-ef-migrations.md) records SQL-first state and EF migrations. This does not rewrite the original historical status or claim all future SQL paths verified.
