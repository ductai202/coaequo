# ADR 0038: A metadata-only platform administration plane

- Status: Proposed
- Date: 2026-12-30
- Slice: 1, 9

## Context

Operators need a directory of accounts, tenants and jobs without switching into each workspace. Tenant isolation and independent migration approval remain essential. ADR 0008 stays historical; this adds a separate platform authority, not blanket tenant access.

## Decision

Add explicit platform-scoped `platform_superadmin` grants and restricted metadata read projections; a tenant admin has no platform access. No wildcard tenant, default impersonation, raw learner/prompt/secret access or domain approval/write. Platform account/tenant lifecycle and safe park/pause controls need explicit scope, reason, preview, current authorization, expected revision and redacted audit. A separate tenant membership acts only in tenant context. Controlled provisioning, no self-grant, high-impact independent authorization. No destructive tenant delete or broad export. See [platform administration](../platform-administration.md).

## Alternatives and trade-offs

| Option | Trade-off |
| --- | --- |
| Tenant-only administration | Strong boundary, but no unified fleet view or incident coordination |
| Global tenant superuser | Convenient, unacceptably broad authority and data exposure |
| Scoped metadata plane (chosen) | More explicit projections and tests; controlled visibility without raw data/business authority |

## Verification and reconsideration

Two-tenant negative access tests, platform grants and revoke/suspend/session checks, metadata marker leak detection, explicit job pause with retained unknown outcomes, command concurrency and audit (P53-P55/T29-T31). Start with simple module in the same database; deeper fleet health in slice 9. Reconsider additional support access only after documented need, user/data-owner authorization, time-bound purpose, audited explicit scope and separate ADR; no silent privilege expansion.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** Tenant-only roles minimize scope but make fleet incident coordination difficult; global tenant superuser is easy but exposes domain data and cross-tenant mutations. Separate platform service/DB offers isolation at higher lifecycle/authorization cost. Metadata-only projection with least-privilege platform grant solves fleet visibility while reserving tenant approval/write to explicit memberships; accepts projection/state checks and independent authorized high-impact management.

**Failure modes and proof.** Tenant admin tries fleet read, revoked platform session resumes, alternate tenant ID supplied, payload/URL/key in diagnostics, pause races dispatch: current grant/scope/version enforced, no raw records, no new sends but preserve unresolved effects. **Observed:** [verification](../runbooks/slice1-verification.md) tenant scope/current DB roles and real Dex/platform allow-deny cases; baseline `dex.stack.spec.ts`, `platform.spec.ts`, `TenantIsolationTests`. These prove scoped paths, not all lifecycle controls or S09 fleet saturation. **Revisit:** Additional support access only on evidenced need, separate time-bound purpose/authorization/audit; no wildcard impersonation. Deeper fleet/control scope remains separate decision.
