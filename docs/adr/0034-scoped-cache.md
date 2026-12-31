# 0034: Exact candidate-response cache and optional semantic retrieval seed

- Status: Proposed
- Date: 2026-12-30
- Needed in: slice 3 (exact), slice 4 (optional experiment)

## Context

Repeated requests can cost time and money, but similar queries often need different evidence. ADRs 0020, 0026, 0029 and 0031 remain: PostgreSQL, gateway's own budget, advanced RAG.

## Decision

Direct route exact cache only for safe bounded candidate responses with complete scope/version/config/input key, TTL, reauthorization and current deterministic revalidation. Never cache final decisions, approvals, target writes or authority. Gateway Coaequo response cache remains off. Semantic candidate-ID seed experiment OFF by default: exact tenant/access/schema/policy/purpose/entity anchors before similarity; retrieve current evidence, exact/keyword check, rerank actual query and fallback full search on uncertainty. PostgreSQL/pgvector; no Redis unless measured. See [context design](../context-engineering.md#3-cache-scope-not-authority-slice-3-exact-slice-4-experiment).

## Advantages

- Test potential retrieval savings without equating similar questions to identical decisions.
- Immediate namespace/epoch invalidation; cache is optional, never correctness authority.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Answer cache by similarity | Saves model calls | Wrong codes/versions/negation, stale access, dangerous merge |
| Exact cache only | Safer/simple | No experiment on reusable retrieval candidates |
| Redis/vector store now | Fast at scale | Extra security/invalidation/operations before evidence |

Costs that we accept: candidate revalidation, conservative misses, possible no speed gain.

## How we check it

P42–P43, P20, P25: ACL/version invalidation and near misses; dev threshold, frozen held-out recall/correctness/false-hit + p95/cost. Any scope breach or dangerous false hit blocks feature; no gain means keep off.

## Reconsider when

Cache misses/cost or PostgreSQL load measured as bottleneck; only candidate reuse, never similarity authority.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** Exact candidate reuse saves repeated work when input, authorization and all revisions match but still requires deterministic revalidation; final result caching conflates performance and authority. Semantic answer reuse saves more calls but can hide subtle codes/negations and stale access. Optional semantic candidate-ID seeds retain real retrieval/re-rank and never grant authority. Off is the baseline, valid deployment choice; a separate Redis/store could isolate load but introduces duplicate invalidation/authorization/operations before measured need.

**Failure modes and proof.** Similar queries differ by code 9, negation, ID, tenant, policy or ACL; epoch/version checks and actual retrieval must prevent stale/foreign evidence. Revoke/model switch during hit must fail admission. Compare off/exact/optional seed with matched workload: hit/miss, full-search recall, dangerous false hits, p95/sample count, cost, invalidation delay. No safety breach; no improvement means OFF. **Observed:** S01 no AI cache or pgvector workload/hit-rate proof; ADR0046 and S03/S04/P42-P43 gates pending. **Revisit:** Cache/store/TTL only if measurable and safe; Vectigal cache ownership remains ADR0044.
