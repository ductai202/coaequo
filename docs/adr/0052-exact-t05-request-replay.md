# 0052: Persist exact T05 request replay identity before dispatch

- Status: Accepted design (owner selected A on 2027-01-01); implementation and runtime gates pending.
- Refines: [0048](0048-staged-multi-entity-migrations.md), [0049](0049-sql-first-state-and-ef-migrations.md), [0051](0051-pre-dispatch-approval-renewal.md).
- Needed before S02 T05 acceptance and 016 dispatch.

## Context

Independent review at `15435e2` found that a successor request can return an old result for an inconsistent repeat and that renewal may return a conflict after a committed request whose response was lost. The original 015 audit and scope records are immutable. A repeat is a receipt lookup, not another approval, new successor, scope change, or authorization to execute.

## Alternatives and trade-offs

| Alternative | Benefit | Trade-off |
| --- | --- | --- |
| A. Add a forward migration before 016 (selected) | Preserves 015 history and enables verified exact request identity for new records | Additional storage, compatibility and upgrade tests; historic records without complete evidence cannot be assumed exact |
| B. Keep 015 untouched without new evidence | No additional schema | Exact replay cannot always be proved; T05 remains unaccepted |
| Rewrite 015 or infer missing request fields from current state | Superficially simpler | Changes applied migration history or fabricates historical provenance; rejected |

## Decision

Use an additive pre-016 migration; keep the existing 015 SQL, approval/transfer history and immutable guards. Persist a versioned normalized request identity alongside durable outcome evidence. Repeat success is permissible only when the exact stored identity is proven and current authorization permits reading that outcome. A different or unproven request is a conflict; historic entries without complete evidence are not backfilled speculatively. Lookup of an already committed receipt must not depend on unrelated target availability. A repeat must not create any new record or renew/start/dispatch a plan. New requests retain all current validation, authorization, expiry, role, scope and no-effect constraints. No new target call, deployment, data deletion or provider access is authorized.

## Failure behavior and release gates

- Missing or mismatching evidence is not a successful replay; return a clear conflict, keep original records intact.
- Lost response and concurrent exact repeats must be safe; mismatched content/versions must not return a different request's result.
- Test fresh DB and populated 014→015→new additive migration, preserve historical provenance and V1 behavior, then observe both business workflow regressions and complete live browser gate on a clean checkout. Record actual evidence in [Slice 2 verification](../runbooks/slice2-verification.md).
- T05 remains NO-GO until independent review and required runtime evidence pass. 016 remains the separate execution gate. No rewrite of migration 015 and no production readiness claim.

## Reconsider when

Measured retry volume, historic remediation needs or a verified incompatible API contract justifies a different design. Review migration, retention, compatibility, and cost with owner before expanding scope.
