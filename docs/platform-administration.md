# Platform administration and AI provider control

Status: Proposed (2026-12-30). This is the control-plane design for screens 20 and 21; it is not implementation or a grant of authority. [ADR 0038](adr/0038-platform-administration.md) and [ADR 0039](adr/0039-provider-control.md) record the choices and trade-offs.

## 1. Roles and scope

Tenant users remain isolated. Add an explicit platform-scoped role `platform_superadmin`, not a tenant membership, wildcard tenant, or database superuser. Authentication uses the existing server-side OIDC session; authorization checks the current platform grant, account status, action, target scope and expected revision on the API. Require fresh sign-in for high-impact actions, independent authorization for granting/revoking privileged roles (no self-grant), denial by default and bounded sessions. A platform operator account is provisioned by controlled bootstrap, never by tenant signup. The actor can separately hold a tenant membership, but must explicitly use its tenant context and normal tenant permissions; the platform role itself cannot impersonate a user.

| Action | Platform super admin | Tenant admin / operator |
| --- | --- | --- |
| Discover tenants, account IDs/status, role summary, scoped job health, aggregate usage | Authorized metadata projection only, paginated/filtered | Own tenant, role-specific |
| Create/suspend tenant; enable/disable account; administer directory and tenant-admin grant | Explicit target, reason, confirmation and audit; no self-grant or implicit tenant membership | Own tenant memberships only, within allowed roles |
| Inspect job | Metadata: tenant/job opaque ID, kind, state, age, counts, safe reason category, trace/correlation ID | Own tenant, actual role/scope grants |
| Park affected intake or pause new dispatch in incident | Explicit tenant/job, reason, preview and confirmation; preserve already sent/unknown outcomes | Tenant operator can pause/resume under existing plan rules |
| Approve mapping, access evidence/raw records, resolve learner conflicts, start/retry migration | Denied in platform context | Existing tenant authorization and independent approval |
| Manage provider/model registry and allowlists, credentials, route policy | Separate staged change and audit; tenant-specific impact shown | Select allowed route/model and budget within own tenant policy |
| Raw records, prompts, responses, key material, account credentials, unrestricted traces | Denied; no impersonation, no global export | Tenant-scoped authorized evidence/debug only where existing policy permits, never credential readback |

Account directory shows the minimal administrative ID, display label, status, tenant membership/role counts and last administrative update; no passwords, private profile or session tokens. Tenant suspension prevents new admissions and tenant sessions as policy requires; a parked/paused job is not marked successful or cancelled remotely. Tenant resume requires normal authorization and recheck of current versions and plan approval; unknown items never blindly replay. Do not delete tenant data as a side effect of suspension. No platform job action may write a target, approve a plan, or discard audit/evidence. No bulk mutation in the first release.

## 2. Screen 20: Platform Console (slice 1 baseline, slice 9 depth)

Separate platform navigation/identity badge; never an ordinary tenant workspace with an all-tenants selector. Overview of tenant/account/job status and disposition counts, no learner-level content. Tenant and account directories, status/role search; job list filtered by tenant, type, state, time and reason. Detail panel with selected scope, previous state and safe next step. Health/usage summaries show scope, observation time and unavailable/stale states. Counts are DB-backed authorized aggregates, no tenant IDs in exported metric labels. Restricted metadata-audit timeline includes actor, action, target, prior/new status, reason, request ID and time; content/credentials excluded. Revoked roles and unauthorized navigation/actions return denied, not a mock successful action.

Minimal slice 1: seeded synthetic tenant/account directory and job metadata, controlled status actions/audit and two-tenant permission tests. No raw debug explorer, impersonation, global data export or broad support access. Slice 9 adds measured queue health, alerts, filters and runbook handoff. EN/VI, responsive accessible tables, empty/no permission/partial data/stale counts/pending suspension/paused-with-unknown states. Show affected tenant/job and consequences before confirm; require reason, neutral cancel and no implied undo of target effects.

## 3. Screen 21: Platform AI Provider Control (slice 3; Tollgate slice 7)

| Section | Information / action |
| --- | --- |
| Registry | Approved adapter/provider identifier and model IDs; served identity, context window, output/tool/structured-response capabilities, limits, status, health checked time, supported purpose and cost/rate policy; planned until verified |
| Credential control | Credential reference and rotation status only. Write-only secure provisioning/rotation replaces secret in approved secret store; never redisplay/copy/download. No secrets in DB, UI response, traces or audit |
| Revision | Current/previous candidate diff, concrete affected tenant routes/jobs, route/model/limits change, reason, compatibility and preflight outcomes, configured test stage and evaluation evidence |
| Route policy | Platform allowlist by tenant and purpose, default and allowed choices, caps/concurrency/rate limits, kill switch; tenant admin selects within own explicit allowance. Show direct vs Tollgate vs recorded replay and who owns budget |
| Release | Draft → validated → gated → scoped canary → active; failed/stale/disabled/rollback-safe. Show gate evidence (NOT RUN until performed), eligible synthetic tenant, stop condition, prior revision and safe rollback |
| Audit | Who changed what and why, tenant scope, before/after revision IDs, health and gate outcome; no credential or raw prompt; deny cross-tenant tenant-admin access |

The registry is not an arbitrary URL/proxy or a model installer. Adapters use allowlisted provider endpoints/headers, TLS and controlled egress; never accept a tenant arbitrary URL/credential reference or follow an untrusted redirect to private/local addresses. Registered model capabilities and provider health are verified against authorized synthetic checks when permitted; unavailable/unknown is not green. Health probes use no tenant records, cost-bearing probes only with approved budget. Replay is labelled, synthetic fixtures only and off outside sample tenant.

### Effective model configuration and switching

At job/investigation creation, resolve and persist immutable `route_policy_revision_id`, `provider_config_revision_id`, requested provider/model (and explicit eligible direct-fallback list if any), capability/tokenizer/price limit versions, purpose, scope, budget and route. Each attempt uses that snapshot, current authorization and emergency disable/revocation check, and records actual served identity and credential version ID (not the secret). New AI jobs use the active revision; running/resumed jobs remain pinned while still authorized/supported, no silent model swap or budget reset. Existing proposals and migration approvals remain historical, unaffected by provider-only config changes; current evidence/schema/policy/plan validation still applies. An old AI response may be admitted only if current authorization, pinned revision eligibility and validation succeed; if revoked, fail safely without accepting partial content. Deterministic migration writes don't depend on AI routing and are not halted/reapproved merely because a provider changed. A new AI investigation is a separately authorized job with its own limits and evidence; never silently resume a revoked route.

- **Direct:** platform allows named verified providers/models; tenant selects a signed route policy and local tenant budget/caps within platform bounds. Fallback only explicitly listed compatible direct adapter/model, pre-evaluated and budgeted; separate attempt reservation, context/window check and cache namespace. Unknown billed attempt never blindly retried.
- **Tollgate:** tenant-specific gateway credential/tenant binding and allowed gateway model contract; gateway owns tenant spend/rate/key policy per ADR 0026, local request/job caps still enforced. No silent direct fallback, even gateway outage or quota/credential revoke. If migration team needs direct, explicit new approved tenant route revision and new job; no bypass of old outstanding costs.
- **Replay:** synthetic demo only, exact recorded inputs/version, no provider key or live fallback; missing recording means typed unavailable, not fabricated answer.

Credential-only rotation has a separate version/audit receipt; atomically activate a validated new reference, existing pinned config may resolve that credential only if adapter/identity/scope unchanged, explicitly compatible, and secret not revoked. Retire old credential after safe grace/drain; if revoked or unresolved, stop affected dispatch and retain pending usage/recovery evidence. Never expose either key. Provider/model/capability or route change advances the scoped dependency/cache namespace, invalidates exact cache admission and requires fresh deterministic context budget calculation and evaluation as applicable. No semantic final-result reuse, no cross-route cache or charge reset. Throttles/kill switch enforced at dispatch and before result use; global kill affects AI only, tenant-scoped disables remain isolated. Already in-flight provider usage may still settle late; do not claim cancellation guaranteed remote stop.

```mermaid
sequenceDiagram
    actor S as Platform admin
    participant C as Control API
    participant DB as PostgreSQL
    participant W as AI worker
    S->>C: Draft revision with reason and tenant scope
    C->>DB: Save immutable candidate and prior revision
    S->>C: Validate and request scoped rollout
    C->>DB: Verify gates and compare-and-swap active revision
    W->>DB: Resolve new job revision or reload pinned revision
    W->>DB: Recheck eligibility, kill switch and reserve budget
    W->>W: Dispatch allowed route and verify served identity
    W->>DB: Settle attempt and preserve revision lineage
    S->>C: Disable or roll back affected scope
    C->>DB: Advance scope epoch, preserve attempt and audit history
```

## 4. Commands and storage contract

Proposed endpoints (names illustrative): `GET /platform/tenants`, `/accounts`, `/jobs`, `/audit`, `/ai/providers`, `/ai/revisions`; POST create/suspend/reactivate tenant/account or park job; POST provider draft/validate/activate-canary/promote/disable/rollback and credential rotate; POST tenant route revision. Every endpoint checks current server permission, explicit target scope and expected version, writes audit with redacted before/after metadata. Commands use optimistic concurrency and idempotency key; duplicate/stale conflict is a no-op with typed explanation, not last-write-wins. Authenticated tenant endpoints do not accept platform flags/tenant override. Mutating commands preview affected scope and require a reason; grants and high-impact promotion/rollback require authorized independent review or an approved emergency disable procedure (re-enable still gated). Prefer explicit scoped rollout; all-tenant promotion requires separately reviewed impact and explicit confirmation. No role changing through self-service, no destructive delete or credential export API.

One PostgreSQL database; separate restricted metadata projection and platform schema/access path (no unrestricted RLS-bypass account). Controlled projection columns and indexes, server authorization plus DB grants; don't use a general SELECT over tenant records. Tenant tables remain tenant-scoped and RLS-protected. See [domain model](domain-model.md#platform-control-plane). Store immutable provider/route revisions, stable active pointers/epoch with atomic compare-and-swap, secret storage reference restricted to worker adapter, and redacted append-only platform audit. Changes and their audit events commit together; durable events invalidate stale config, but each dispatcher rechecks authoritative row so a lost event cannot admit revoked work. Versioned rollout gates reference explicit report hashes, not a mutable success flag.

## 5. Safety and release criteria

- From slice 1, test tenant role vs platform role, account suspension/session revocation, metadata-only scans, cross-tenant ID manipulation, no raw debug leak, deny platform domain write/self-grant and stale concurrent command.
- From slice 3, replay/scripted provider adapters cover route pinning, concurrent activation, incompatible model/window/identity, faulty credential rotation, kill switch, explicit rate/tenant caps, cost unknown, cache/config invalidation and per-tenant canary/rollback. No real secret or external calls in PR. Candidate gate uses versioned portable expected outcomes/rules and approved held-out/live evaluation only with budget; never promote based on health alone. Policy config revision is not a business-rule/policy approval.
- Slice 7 exercises two tenant-specific gateway bindings/delegated quota; Tollgate failure cannot generate direct traffic; a new route requires new job. Slice 9 exercises platform observability/runbooks, synthetic canary, rollback and permission/secret scanning/SBOM. No rollout to real customers or production-readiness claim.

See [failure catalogue](migration-execution.md#failure-catalogue) P53-P60, [threat model](threat-model.md), [evaluation](evaluation.md), and [operations](operations.md).
