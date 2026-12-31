# 0036: Fail closed when a target write has no provable outcome

- Status: Proposed
- Date: 2026-12-30
- Needed in: slice 1
- Refines ADR 0006: two negative lookups or local lease expiry alone do not authorize another non-idempotent write.

## Context

An external LMS may accept a request but lose the response, or process it much later. The worker cannot distinguish no write from a write not yet visible. A non-idempotent retry can create another business effect. A dispatcher may pause after the Sending commit and final lease check, then resume after another worker acquired its lease. Local epoch fences stale database updates, not remote dispatch.

## Decision

Persist intent/key/payload hash/expected target version before dispatch as in ADR 0006. Same stored idempotency key only within connector's proven retention and same request semantics, after authorization/version recheck. After key expiry or without idempotency, reconcile by authoritative stable identity and expected values; retry only if target's documented consistency and bounded late-commit contract prove absence and no prior in-flight request can still commit, AND former dispatchers are provably unable to subsequently send (verified termination/isolation or effective target-side fence/idempotency), plus current approval/version allows it. Recheck lease before dispatch but do not treat local lease as remote fencing. If either proof absent, park Unknown, even if lookup is empty. Otherwise hold as Unknown for operator with evidence; no blind repeat, no Completed plan. A child plan for unresolved items needs new validation/approval, still cannot resend a possibly committed item without safe evidence. Late duplicates detected/reported, never silently fixed. See [execution](../migration-execution.md#resolving-an-uncertain-item).

## Advantages

- Protects business effect integrity and makes ambiguity explicit.
- Exactly-once claim still limited to target guarantee.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Retry after timeout or two negative reads | Faster | Eventual consistency/late commit creates duplicates |
| Never retry any target | Safe but stalls | Idempotency or authoritative absence may permit recovery |
| Distributed transaction | Atomic if supported | Simulated REST boundary not participating |

Costs that we accept: some records held for manual reconciliation, additional lookup and audit.

## How we check it

P5–P9 and P48/P49: simulator commits then drops response, both modes, delayed visibility and lost acknowledgment; pause old worker after Sending and lease check then resume before dispatch after expiry. Assert no new blind non-idempotent write; if target cannot fence zombie dispatch, hold Unknown/reconcile rather than claim lease prevents it. Detect mismatches even with equal counts.

## Reconsider when

A connector provides a stronger provable operation status, idempotency or conditional write contract.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** A transport timeout says nothing about target commit. Retrying after two negative reads may duplicate a pending late effect; a local lease cannot fence a remote sender. Never retrying even a provably idempotent operation sacrifices safe recovery. Conditional writes/operation status can help if actual target supports them; distributed transactions do not fit independent REST. Park Unknown and retain owner when no proof: accepts held work rather than duplicate business effects, permits unaffected scopes to proceed.

**Failure modes and proof.** Commit then lose response, stale read, expired key, zombie after final lease check, same key changed request: only stronger contract + current authorization permit safe retry. A refused newer replay before its own send must not release original unknown owner; late proof settles actual attempt once with historic approval. **Observed:** [Slice 1 verification](../runbooks/slice1-verification.md), `CrossPlanArbitrationTests`, `ApprovalRenewalTests`, `TargetContractTests` record real synthetic PG/HTTP exact replay, weak-target proof retention and migration 010 refusal regression. 100k zero final Unknown is not proof of all schedules or actual LMS. **Revisit:** Verified target retention/status/consistency or atomic condition could warrant reviewed adapter-specific extension, never generalized exactly-once.
