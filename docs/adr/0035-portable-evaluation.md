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
