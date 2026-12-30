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
