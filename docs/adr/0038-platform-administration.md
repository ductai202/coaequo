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
