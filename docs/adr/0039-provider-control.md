# ADR 0039: Versioned platform AI registry and scoped route policies

- Status: Proposed
- Date: 2026-12-30
- Slice: 3, 7, 9

## Context

Model and provider changes must be practical without hardcoding configuration or silently changing an investigation. Existing direct/replay and optional Tollgate decisions (0015, 0016, 0026) are retained; context/cost controls 0032/0034 and gated releases 0037 apply.

## Decision

Platform admin maintains registered adapters/models, capability/limits/credential references and scoped tenant route policies; tenant admin selects within the allowlist and caps. Credentials are write-only references to secret storage, rotated and audited without exposure. Draft immutable revisions, preview impact, validate identity/capability/budget, replay and approved held-out evaluation, scoped canary and atomic promotion/rollback; current authoritative eligibility and kill switches checked at dispatch/result admission. New jobs resolve active revision; existing jobs pin route/model/caps and either continue within authorized config or pause/abstain. No hidden substitution, no automatic gateway-to-direct fallback, no changes to past decisions or approvals from model switch, no lost/undercounted pending billing. Config/credential revocation and cache/window changes invalidate relevant scope; deterministic execution independent of AI. See [platform provider control](../platform-administration.md#3-screen-21-platform-ai-provider-control-slice-3-vectigal-slice-7).

Mode-specific ownership and the distinction between pinned local config and observed upstream Vectigal policy are clarified by proposed [ADR 0044](0044-vectigal-control-ownership.md); the accepted gateway decision 0026 stays historical.

## Alternatives and trade-offs

| Option | Trade-off |
| --- | --- |
| Static environment variables | Simple deployment, slow changes and poor review/audit lineage |
| Change model globally at runtime | Convenient but unsafe replay, unknown cost and cross-tenant blast radius |
| Versioned scoped registry (chosen) | More state/validation and measured rollout, bounded impact and reproducible decisions |
| Separate provider-control microservice | Operational isolation, but no measured need; same module/database sufficient |

## Verification and reconsideration

P56-P60/T32-T35: stale concurrent promotion, unauthorized provider/model/credential/endpoint, scoped canary/rollback, new vs pinned in-flight jobs, revoked credential/kill/cache, Tollgate failure and cross-tenant route/cost. Offline deterministic replay and separate approved live held-out gate. Never waive safety failures. Reconsider richer provider gateway/control service only after measured operational need; approved config reference is not an instruction to bypass tenant quota.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** Deployment env is simple for one operator yet obscures model history and cannot safely scope a switch; mutable global runtime model silently substitutes old jobs and expands blast radius. Separate control service increases isolation/lifecycle at distributed consistency cost before measured need. Immutable scoped revision registry preserves exact local attempt provenance and controllable rollout; costs include validation/state/UI. ADR0044 limits gateway ownership so the registry isn't a second upstream control plane.

**Failure modes and proof.** Concurrent stale drafts, foreign key/alias, revoke mid-step, changed tokenizer/window/tool, unknown receipt after rollback and gateway outage: one CAS winner; new jobs bind current revision, old job rechecks eligibility/compatibility or parks; no silent substitution/direct fallback/cost loss. Rollback creates audited new revision, doesn't undo past external effects. **Observed:** S01 approval lineage and deterministic core, not runtime registry/provider rotation. S03 and S07-T01, P56-P60 remain unrun in baseline. **Revisit:** Measure operator effort/drift/contended configuration before separate service; capability matrix, live budget, rotation windows and rollout thresholds unresolved pending contract and approved tests.
