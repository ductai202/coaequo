# 0033: Human-reviewed and scoped domain precedents

- Status: Proposed
- Date: 2026-12-30
- Needed in: slice 4, extended in 5

## Context

Useful decisions recur across compatible imports; a wrong reusable mapping can also recur at scale. ADR 0018 remains: AI proposals are never auto-accepted.

## Decision

Memory is an immutable versioned precedent derived from an authorized human-approved mapping/resolution and evidence references, scoped to exact tenant/access/source and target connection/entity/schema/DSL/policy versions, with freshness, provenance, expiry and revocation. Separate audited promotion/review action; no generic personal chat memory or model auto-learning. Eligible precedents seed candidates/explanations only; deterministic current checks, human decision and independent migration approval still apply. Recheck current ACL/dependencies at read and use, stale/revoked excluded immediately. See [context design](../context-engineering.md#2-versioned-domain-memory-slice-4-candidates-slice-5-investigations).

## Advantages

- Reuse domain evidence transparently without carrying stale authorization.
- Old decisions remain traceable while new decisions remain reviewable.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Model self-written long memory | Less human effort | Poisoning, uncertain provenance, private data |
| Reapply prior accepted mapping automatically | Fast | Schema/policy/record may differ; no fresh approval |
| No memory | Simple | Cannot measure repeated-review workload reduction |

Costs that we accept: exact scope reduces reusability; promotion, revalidation and revocation need tests.

## How we check it

P40–P41, P25; same label/different tenant, schema and policy, revoked approval/evidence, late worker invalidation, no automatic acceptance; compare candidate quality and review effort with memory off.

## Reconsider when

Measured reuse benefit is absent or compatible versions require an explicitly reviewed compatibility rule; no unchecked semantic reuse.
