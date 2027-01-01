# 0055: Fail closed on policy exceptions; revise policy and revalidate instead

- Status: Accepted design (owner selected A on 2027-01-01 at 19:48 VN)
- Needed in: S02 T05/T06 and all later policy-controlled paths
- Refines: [0045](0045-multi-entity-execution-contract.md), [0050](0050-trusted-bundle-verification.md), [0051](0051-pre-dispatch-approval-renewal.md), [0053](0053-audit-only-merge-candidate.md), [0054](0054-partial-bundle-expiry-successor.md). The existing V1 contract is unchanged.

## Context

A record can fail a business rule while a Steward, Approver or administrator believes the result is exceptional. The approval must authorize only a deterministically verified set and not become an alternate authority to edit rules, waive hold reasons or promote excluded items. Long-running migration also requires preserving the precise old rule and approval associated with each possible effect.

## Alternatives and trade-offs

| Alternative | Benefits | Cost / risk |
| --- | --- | --- |
| A. No per-record override; publish a supported new policy revision and revalidate/reapprove (selected) | Single policy authority, repeatable outcomes, narrower permission model and complete provenance; simpler to reason about replay and tenancy | More review time and deliberate manual handling for genuine exceptions; change must go through a supported rule configuration or a later separately designed policy capability |
| B. Distinct exception-review workflow with immutable scoped waiver | More flexibility for a genuinely one-off business case | Requires new typed waiver contract, authorizing roles and independence rules, lifetime/revocation, impact scoping, precedence, concurrency, expiry and downstream reconciliation evidence; increases the chance of conflicting rule authority and accidental broader approval |
| Direct administrative waive, edit old rule or approve a Held item | Quick apparent resolution | Invalidates deterministic evidence or scope, permits unauthorized writes and conflicts with separation of duties; rejected |

## Decision and consequences

- In S02 and the current synthetic policy contract, no user/admin role, API input, UI action, AI suggestion, approval reason or candidate audit receipt can waive a failed rule or make Held/Blocked items dispatchable. Unknown/unsupported policy contracts, malformed rules, evidence or currentness uncertainty fail closed.
- The supported current change is the bounded record-review threshold, via the current tenant Steward policy activation with expected revision and reason. The threshold identifies a high-risk exact review; it is not a rule exception or itself permission to execute. Activation is not approval. The present service is deliberately not a generic policy editor. Arbitrary new rule semantics require future explicit specification, validation and versioning, not a hidden override field.
- New legitimate policy behavior requires a new published immutable policy revision (and deterministic support for its contract); explicitly verify its currentness and revalidate source/mapping/conflict/parent/target evidence and exact intended item set. A separate current independent Approver authorizes a newly verified scope; Operator action is still distinct. No old hash, approval, effect, uncertainty or audit row is edited. Policy-change successor and partial-expiry successor are separate triggers and only permit the previously agreed proven never-sent subset.
- Existing safety exclusions (e.g. merge candidate, deactivation, explicit clear, invalid/unmapped status, unknown identity or ownership) remain held unless a later owner-approved, independently verified supported capability explicitly changes their semantics. Audit-only MergeCandidate is not a waiver. Do not use a new policy revision to circumvent a rejection or promote unresolved effects.
- User experience: explain the rule and precise reason, identify excluded rows and current policy revision, distinguish historical approval from current authority, show supported configuration or re-review flow where appropriate. Do not expose an Override button or generic permission/role grant. Platform staff have no implicit tenant decision authority.

## Acceptance / evidence

Existing local evidence: BundleApprovalScopeTests rejects an unrecognized synthetic policy contract; actual T05 synthetic HTTP verifies policy revisions, stale authority, exact threshold, separate independent approval, Held high-risk exclusions and zero execution effects. The 015b candidate and fresh verification runbook records one selected/four unselected held items, without effect, attempt, link or typed simulator receipt. This validates bounded behavior, not a generic exception policy capability. No new schema migration is required for this decision.

T06 and later must preserve these checks at admission and when policy changes, with archived original outcome/approval and no new authority inferred from old evidence. Test stale/unsupported policy, threshold edges, independently reviewed new revision, Held exclusions, and denied non-Steward/foreign request using disposable synthetic fixtures. Production rollout, hosted CI and actual multi-entity dispatch are separate gates, not proven by this decision.

## Reconsider when

A concrete business exception cannot reasonably be represented by a supported policy revision and measured evidence shows real value. Only revisit via separate owner-approved ADR with typed scoped waiver, non-overlapping authority, independent decision maker, exact immutable provenance, expiry/revocation, deterministic evaluation and recovery tests. Keep override absent until those gates pass.
