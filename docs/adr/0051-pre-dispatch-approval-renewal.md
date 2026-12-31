# 0051: Reauthorize expired unchanged V2 scope before dispatch only

- Status: Accepted (owner selected option B on 2026-12-31)
- Date: 2026-12-31
- Needed in: S02 T05, after initial bundle approval; T06 separate partial-execution gate
- Refines: [0011](0011-approval-binding.md), [0045](0045-multi-entity-execution-contract.md), [0048](0048-staged-multi-entity-migrations.md), [0050](0050-trusted-bundle-verification.md). Existing V1 expiry renewal in migration 010 is unchanged.

## Context and decision drivers

A human review may expire while work is waiting for an independent decision or before the operator runs an approved plan. The V2 bundle can contain multiple typed source members, dependencies, policy and evidence revisions. Its approval binds exact immutable logical scope; an expired approval is no longer authority. The goal is a useful waiting workflow without silently expanding scope, invalidating historical provenance, weakening independent review or creating a route around a rejected request. T05 schema 015 is approval-only; no V2 dispatch or effects are allowed.

## Alternatives and trade-offs

| Alternative | Benefits | Costs and risk |
| --- | --- | --- |
| A. Lock expired V2 scope in 015; defer reauthorization | Smallest implementation and test surface, clearly nonconsumable after expiry. | Users who wait beyond expiry cannot continue unchanged pending work, forcing manual intervention. A later solution is still necessary. |
| B. Explicit pre-dispatch same-scope reauthorization (selected) | Unchanged planned work can be reviewed again after expiry; preserves independent human decision, original approval history, and normal business usability. | Extra lifecycle, immutable linkage/membership, currentness verification, concurrency/idempotency and independent-role tests. More effort now; no assumption that expired or rejected approval can be reused. |
| Auto-extend expiry or clone plan to avoid old review | Reduces waiting and manual requests. | Weakens evidence and reviewer separation, can enable approval shopping and changed-scope ambiguity. Rejected. |

## Decision and rationale

Choose B only for **pre-dispatch, unchanged V2 scope**. The prior current approval must be expired Pending or Approved, with no prior effect, attempt, transfer or execution; no approved-but-rejected/declined path. Reauthorize by explicit current Engineer request with reason, expected plan and approval version, exact same canonical logical scope, immutable item membership, same sealed members/mapping/policy/target namespace and required current evidence. Use ADR0050 independent bounded semantic verification at request/decision and exact same local transaction recheck of current scope. Fresh independently authorized Approver must not be requester or original creator. New request is Pending and binds exact unchanged scope; it never resumes, starts or dispatches work. A decision is recorded with explicit reason and current versions.

Retain each approval and its membership; link new to superseded approval in one immutable lineage. Previous decision, expiry, scope digest and historical audit remain visible and unaltered. Enforce a single active request/one winner and exact idempotent replay, reject version/scope changes, expired/stale independent decisions, or repeated same-scope rejected request. Do not reset a rejection into a fresh request. Policy or source changes require explicit new validation and distinct successor evidence, not renewal. No approval shopping.

Separate future case: a plan with partial execution, prior effect/attempt, Sending/Unknown or paused remaining scope must not use this pre-dispatch flow. Such recovery stays in its original approval/effect/ownership lineage, requires a dedicated 016/later tested contract; no effect simulation by weakening 015. V1's existing migration-010 behavior is independent and untouched. 015 may only manage human approval and scoped successor workflow; no wire intent, attempt, effect, link write, lease, scheduling or dispatch. Even a valid approval is not an operator start grant.

## Failure handling and rollback

If source/policy/target/case/version/member/current role differs, verification unavailable, expiry evidence ambiguous, or any attempt/effect/transfer exists, fail closed without authorizing or starting anything. Store new request and supersession audit atomically; concurrent requests yield one winner, retry exact same command returns same result if proven; mismatch returns an explicit conflict. Keep old audit/membership and veto read-only. A rejected renewal must not cause old approval to be treated current. Historical approval records remain attributable; if a stage is rolled back, disable new admission and use reviewed additive correction without rewriting approval history. 016 must reverify own current authorization and actual write prerequisites.

## Evidence and verification

Owner chose B on 2026-12-31 at 11:47 VN. This is a design decision, not shipped or tested behavior. [Slice 2 evidence](../runbooks/slice2-verification.md) records T01–T04 local synthetic validation gates, not V2 approval or renewal. Initial T05 UI mock tests were written; backend completion is pending. Required normal synthetic business workflow tests: expired Pending and expired Approved unchanged pre-dispatch scope, new independent approval and preserved original history, no auto-start; explicit decline/reject remains final for unchanged scope; exact scope/currentness and reviewer role changes deny; concurrent request and repeated retry yield one winner; V1 unaffected; no V2 dispatch, target effects or execution-related states even after new approved request. Document measured tests separately from planned gates. No partial/paused renewal or production limit implied.

## Reconsider when

Observed wait-time/expiry distribution, review volume or recovery needs justify revising expiry duration or adding a separately proven partial/paused flow. Compare usability against long-lived authorization risk; obtain owner decision and verify exact current remaining scope and original historical effects before broadening. Never remove rejection veto or independent reviewer checks.
