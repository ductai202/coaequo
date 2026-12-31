# Parallel workstreams and integration gates

**Planning update, 2026-12-31.** This is a scheduling overlay for the approved implementation plans, not a new architecture decision or release authorization. Work is parallel only when it has no dependency on an unaccepted contract, no shared file ownership and no shared mutable execution environment. See [plan index](README.md), [shared contract](00-plan-contract.md), [S02 plan](02-courses-enrollments-conflicts.md), and [S02 verification](../../runbooks/slice2-verification.md).

## Ready / gated graph

| Lane | Work available now | Deliverable | Acceptance boundary |
| --- | --- | --- | --- |
| A: S02 implementation | T01–T04 bounded evidence recorded; T05 not accepted | Current clean checkpoint plus explicit missing evidence | T05 remains gated; 015 inactive, no V2 dispatch. T06–T09 remain unstarted. |
| B: Evaluation assets | Synthetic, portable mapping cases and deterministic expected labels | [Versioned development dataset](../../../evals/packs/course-mapping-v1/README.md), input/expected separation, schema and manifest checks | Dataset validation is not a model evaluation; S03 implementation and corpus freeze still require S02 acceptance. |
| C: Operational documentation | Existing import/profile incident evidence, resource safety, documented planned failure modes | [Incident playbook](../../runbooks/data-pipeline-incident-playbook.md), triage and recovery decision points | Documentation only; no actual incident or recovery drill inferred. S09 acceptance unchanged. |
| D: CI and test design | Inspect existing CI gates; plan bounded fixture/test evidence and future CI lanes | [Evidence matrix](../../runbooks/ci-release-evidence-plan.md), isolation and local resource discipline | No live AI, CI workflow change, hosted run, or release claimed. |

Lanes B, C and D may execute concurrently against the same read-only accepted baseline. They produce distinct artifacts; none changes S02 runtime or anticipates unaccepted API behavior. S03–S10 runtime gates remain as in the plan index. An unfinished lane must neither block unrelated ready lanes nor be considered complete because another lane finished.

## Integration protocol

1. Coordinator records a clean baseline commit, task scope, owned paths, acceptance command, and remaining dependency for every lane. Agents work in separate worktrees if they require source changes/builds; for small independent documentation/data additions, exclusive path ownership suffices. No agent writes a shared index or commits from a shared working tree.
2. Run lightweight static validation concurrently. Serialize build, browser, database, broker, container, and load tests on a resource-constrained host unless measured isolation/headroom supports parallel execution. A cooling pause is not a failure or a reason to bypass a gate; preserve the last observed result and avoid interfering with other applications.
3. Review each patch against the approved plan and existing conventions. Integrate one logical change per commit, with explicit file staging and a clean diff check. Record exact SHA, observed test evidence, and missing checks; distinguish source-only, mock, real integration, and hosted CI outcomes. Never extrapolate or claim release readiness from a plan or a fixture-only check.
4. Block only the dependent lane when a gate is missing. Preserve incomplete work separately and retain previous verified runtime behavior. Resume the gated lane only when its prerequisite can be implemented and verified in the normal authorized workflow. Any material architecture change requires an ADR with alternatives, trade-offs, selection rationale, evidence and owner decision. Publishing requires the owner's separate authorization.

## Handoff template

| Work item | Local commit | Observed evidence | Remaining gate |
| --- | --- | --- | --- |
| One independently integrated item | Exact SHA or pending | Commands/results and scope | What remains unproved, or none for the artifact itself |

Never label a slice accepted merely because preparation work from later slices is ready. Keep the same source of truth for release and migration state.
