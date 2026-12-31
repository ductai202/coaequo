# 0048: Stage multi-entity validation, approval and dispatch in additive migrations

- Status: Accepted (owner selected option A on 2026-12-31)
- Date: 2026-12-31
- Needed in: Slice 2 T04–T06, before Slice 3
- Refines: [0045](0045-multi-entity-execution-contract.md); the phased safety invariants remain unchanged.

## Context and decision drivers

Slice 1 shipped schema 010 and preserved legacy learner effects, approval lineage and unresolved identity ownership. Slice 2 adds 011–013 for typed inputs, policy and conflicts before introducing V2 validation, high-risk approval and dispatch. These operations have different consequences: validation is read-only toward the target, approval authorizes exact scope but does not send, dispatch can create irreversible remote effects. The original proposal allowed a single unshipped 014 to evolve through disposable database stages. We need independently reproducible negative gates across upgrades, not merely tests against the final possible schema.

## Alternatives and trade-offs

| Alternative | Benefits | Costs and risks |
| --- | --- | --- |
| A. Three additive migrations (selected) | Durable checkpoint at each capability boundary; reproducible intermediate schema; tests and reviewers can independently prove approval and dispatch are still forbidden. | More migration wrappers, intermediate readiness checks/CI cases and coordination; reservations for S03 move forward by two IDs. Does not by itself prove authorization or remote atomicity. |
| B. One final unshipped 014 | Fewer files and one upgrade for S02; easier early prototype edits with fresh disposable databases. | Intermediate test schemas are not durable migration versions; reusing a database with a different definition under the same recorded ID would misrepresent its schema; independent stage and failure evidence is harder to reproduce. |

## Decision

Choose A, retaining 001–013 and all historical V1 data. Allocation (not an assertion that the SQL or checks have shipped):

| Migration | Capability boundary | Required negative gate |
| --- | --- | --- |
| 014 (T04-A/B) | Typed mapping, sealed input graph, validation and immutable logical intent | V2 approval, start, effect/attempt insertion and dispatch remain forbidden. |
| 015 (T05) | Independently authorized exact digest/role/current policy approval; explicit successor transfer contract | No V2 start/dispatch/effect attempt; stale, self, rejected or changed-scope approvals fail closed. |
| 016 (T06) | Typed admission, owner arbitration, immutable exact wire intent, parent preconditions, dispatch and outcome proof | Disabled by default; no effect outside approved pins, supported capability, current role/policy, exact identity and authoritative receipt. |

S03 reserves 017 ProviderRegistry, 018 AiJobsAndBudget and 019 CandidateCache (candidate cache conditional on its gate). Confirm actual registry before implementation. A migration definition is immutable once applied to a persisted/shared/deployed database; during development only untouched disposable databases may consume changed draft definitions. Verify fresh installation and populated 010→011→012→013→014→015→016. Old API/worker selectors stay V1-only unless an explicit typed route handles V2. Schema readiness must prevent execution against missing stages. No auto-enable on upgrade.

## Failure handling and rollback

If an upgrade, canonical digest, RLS/role guard or preservation check fails, stop the next gate and keep V2 writes disabled. In a test, discard only the explicitly disposable database and replay from known prior migrations. For a persisted database, use an audited corrective additive migration or the recovery process in [0042](0042-recovery-quarantine.md); never silently change recorded history, drop ownership, or downgrade across a possible remote effect. Even after 016, disable new admissions on rollback and settle previously possible effects by authoritative proof. No blind replay or fabricated parent proof.

## Evidence and verification

The owner chose A; this is a design decision, not a runtime result. Slice 1 evidence is in [slice1-verification](../runbooks/slice1-verification.md). Slice 2 stage tests and actual results are in [slice2-verification](../runbooks/slice2-verification.md). At decision time 014 was under development; 015 and 016 were not implemented. Each stage must separately demonstrate its negative gates, populated predecessor upgrade and fresh schema parity, legacy approval/Unknown preservation and exact readiness. Require independent code review and synthetic end-to-end evidence before enabling V2; do not infer multi-entity capacity or production readiness from Slice 1 throughput.

## Reconsider when

Only with new owner review if future deployment requirements mandate an atomic one-version upgrade or measured migration overhead materially limits recovery objectives. Do not combine already recorded stages; maintain equivalent fail-closed gates and reproducible evidence. Normal subsequent feature changes use new IDs.
