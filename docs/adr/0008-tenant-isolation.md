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

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
The project has shared PostgreSQL/runtime, so isolation is tenant-conditional rather than physical. `Store.OpenAsync` sets transaction-local tenant scope; a nonowner application role with no BYPASSRLS, FORCE policies, composite keys and explicit tenant filters protect ordinary query mistakes. Identity, platform and work discovery have separate narrow DB roles; platform sees metadata-only, scheduler sees only tenant work hints. Application-only filters are cheap but fragile under hand-written SQL; separate databases/processes offer stronger resource/administrator isolation but multiply backups, migrations, connections and deployment cost. Keep shared scoped tables for synthetic scope; no cross-tenant cache or unscoped data-access API.

**Costs and failure limits.** RLS does not independently establish the trustworthiness of the tenant GUC or authenticated actor; a compromised shared application credential, privileged migrator or arbitrary in-process code is outside this double-filter protection. Do not promise that two independent mistakes are always needed for a leak. Security-definer procedures require fixed search path, scoped actor/grant checks, narrow privileges, append-only audit and a tested non-superuser deployment model. Policy activation in 012 uses tenant NO KEY UPDATE and membership/account SHARE; an actual deadlock with role-change audit FK was corrected, reinforcing the need for a consistent lock order. A read-only target link is evidence, not a permission to mutate. [ADR 0041](0041-scoped-work-admission.md) and [ADR 0042](0042-recovery-quarantine.md) refine cross-role discovery and restore boundaries.

**Evidence and gate.** [S01](../runbooks/slice1-verification.md) records tenant transaction/pool, distinct target namespaces, scoped roles/platform denial and metadata-only degraded discovery tests. The redaction regression found learner keys in default HTTP paths; filters removed the tested markers in bounded later windows, not a certification of all logs. [T01–03](../runbooks/slice2-verification.md) verified composite provenance/RLS, cross-tenant/current Steward checks and forged conflict receipt fail-closed logic. S02 full V2 execution, S03 AI tools/cache and S04 retrieval scoping remain unrun; S09 must prove actual deployment roles, pool rollback/no-scope reentry, backup/restore quarantine, redaction and resource isolation before any real pilot. Consider dedicated tenant DB/storage/key boundaries where contractual, legal or workload-isolation requirements justify the operational cost; verify the requirement, then compare scoped shared model with physical isolation rather than assuming RLS is a hostile-code sandbox.
