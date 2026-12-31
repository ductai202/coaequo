# 0027: Evaluation in .NET, with exact scores first

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 3

## Context

Without measurement, every AI decision above would be a matter of taste. Most evaluation tools are written in Python.

## Decision

- Write a .NET console program that runs three separate evaluations: mapping, retrieval, and investigation. It calls the same code as the application.
- Compute precision, recall, abstention, and tool scores with our own exact code.
- Keep 40% of the cases held out, and separate failures of the system from failures of the model.
- Decide releases by written rules, with fixed rules for safety.
- Use Microsoft.Extensions.AI.Evaluation for reports, cached answers, and the judge for explanations.
- Pull requests replay recorded answers. Live runs start by hand, with a spending limit.

## Advantages

- The score for mapping is a comparison with a known answer, and needs no second model.
- Pull requests cost nothing and give the same result each time.
- No Python anywhere in the pipeline.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Python tools such as Ragas or promptfoo | More ready metrics | A second language for results that are mostly simple comparisons |
| Hosted evaluation service | Comfortable interface | An account and external data for every contributor |
| Judge model for everything | Fast to build | A model would grade what can be computed |

Costs that we accept:

- We write and test our own metrics.
- Replay does not notice that a provider changed its model. Live runs do.

## How we check it

The [checks of the evaluation itself](../evaluation.md#is-the-evaluation-itself-right): known right answers must pass, empty and constant answers must fail, and metrics match a calculation by hand.

## Reconsider when

We need metrics that are hard to build correctly.

## Retrospective review (2026-12-31; explanatory, not a new decision)

Runtime choice concerns Coaequo's runner, not corpus, expected outcomes or rules. [0035](0035-portable-evaluation.md) explicitly refines this historical ADR: portable dataset/check specification first, optional .NET runner calling real app boundary. Cross-language reuse allowed without adding Python service. Exact DSL/field, ranked/cited ID, action, end-state and abstention assertions are more reproducible than judge-only grading; only subjective explanations merit calibrated independent judge.

Partition by family/provenance, not random lines; dev examples excluded from holdout. Expected outcomes independently curated, dataset/rule hashes, sample counts and per-kind results, replay vs live separately. Test known good/bad, constant/always-abstain, one changed ID/rule/version, missing/malformed response. No held-out tuning. PR replay no live spend, manual budgeted trials measure correctness, uncertainty, cost/p95 and written gates.

**Evidence:** [0046](0046-retrieval-activation-and-immutable-facts.md) records initial portable mapping corpus v1 as 20 dev/zero holdout; [S01](../runbooks/slice1-verification.md) shows deterministic execution/CI, not model-quality score. Historical 40% holdout is a design intention, not observed protected set. Independent held-out and retrieval/investigator families pending; no claimed release improvement. Reconsider a metric only if exact checks cannot capture outcome; never replace safety gates with subjective score.
