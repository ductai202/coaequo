# 0008: Separate tenants in the application and in PostgreSQL

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

One forgotten filter would show one customer the data of another. AI adds paths: retrieval, tools, and caches.

## Decision

- Every tenant-owned table has `tenant_id`, and application queries filter by it.
- Row-level security checks the same thing with a tenant set for each transaction.
- The application role does not own the tables and cannot bypass the policies.
- Cache keys, object paths, and tool scopes contain the tenant too.

## Advantages

- Two independent mistakes are needed for a leak.
- The same approach works in Tollgate, so it is already proven in a sister project.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Application filters only | Simplest and fastest | One mistake is enough, and raw SQL is common here |
| One database per tenant | Strongest isolation | Migrations and connections multiply. It suits few large customers |
| One schema per tenant | Clear separation | The same operational cost, and shared pools can still mix them up |

Costs that we accept:

- Every transaction starts with one extra statement.
- Maintenance jobs need their own, audited role.

## How we check it

Each endpoint, tool, and search runs with two tenants. A second test removes the application filter and expects no rows.

## Reconsider when

A customer requires physical separation.
