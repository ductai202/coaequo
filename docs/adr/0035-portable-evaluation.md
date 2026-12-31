# 0035: Portable evaluation data and controlled few-shot examples

- Status: Proposed
- Date: 2026-12-30
- Needed in: slice 1 baseline, slice 3 onward
- Refines ADR 0027: a dataset/check specification is language-independent; a C# runner is an optional application integration, not part of the dataset.

## Context

A reliable eval is curated cases with independent expected outcomes and explicit objective checking rules, not a particular runtime. Few-shot examples can help structure or abstention but can also leak reserved answers.

## Decision

Version a portable synthetic corpus with cases/fixtures, expected outcomes, deterministic declarative assertion rules, split/family and provenance, review status and predeclared gates. Deliver dataset independently, execute only when requested/approved. Use C# for any Coaequo application integration; runner calls actual app boundary, no new Python service. Objective mapping/DSL, retrieval IDs, safety and end-state checks deterministic; optional calibrated independent judge only genuinely subjective explanations. Keep dev-only curated few-shot manifest separate from frozen held-out; exact/near duplicate and family isolation; compare with/without examples, maintain RAG ablations. Replay CI no live calls; live dev/held-out only manually budgeted. See [evaluation](../evaluation.md).

## Advantages

- Data can be reviewed and reused across adapters independently of code.
- Objective correctness not delegated to a model; no test-set tuning.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Dataset tied to C# tests | Easy to start | Data, label and check decisions hidden in one runtime |
| Model judge for all outcomes | Fast rubric creation | Objective assertions cheaper, auditable and reproducible |
| Tune using held-out examples | Better observed score | Invalidates comparison |

Costs that we accept: independent label and rule review; optional manual live evaluation cost; no automatic claimed improvement.

## How we check it

P44, P21, P35 and [eval self-checks](../evaluation.md#is-the-evaluation-itself-right); manifest validation, known correct/wrong fixtures, no label leakage or family overlap, versioned exact rules, frozen held-out and measured ablation.

## Reconsider when

An objective metric is genuinely impossible to express; add reviewed subjective method, not a replacement for safety checks.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** A dataset is cases, oracle and declarative rules; a runtime is not required. xUnit-only labels reduce portability and hide oracle coupling to implementation. Model judges offer nuance but may accept plausible false facts; objective deterministic checks are auditable and reproducible, calibrated subjective grading only when necessary. Random splits can leak paraphrases; family holdout prevents optimistic generalization but needs review. Few-shot dev experiments must not access frozen labels.

**Failure modes and proof.** Wrong ID/action/reference, fabricated fact, unsafe effect, malformed and always-abstain outputs; grader self-checks see known good/bad cases and separate error/abstain/coverage from safety. Freeze independent fixture/family/rules/gates before comparison; no label leakage via retrieval/example/memory/cache. Report replay vs live and cost. **Observed:** eef8d27 manifest: 20 dev, zero heldout, draft, NOT RUN; `PortableContractTests.cs` covers starter contract in hosted native suite. This is schema evidence, no model score. P44/P21/P35 pending. **Revisit:** Subjective method needs human calibration; full independent corpus and thresholds remain open, never tune to held-out.
