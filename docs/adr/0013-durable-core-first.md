# 0013: The durable core before AI

- Status: Accepted by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

The project should show AI integration. AI is also the part that is easiest to demonstrate without proving anything.

## Decision

- Slices 1 and 2 move data safely, without AI.
- AI starts in slice 3, and is always compared with the rules from slice 1.
- Each slice runs from the interface to the database.

## Advantages

- AI gets a measured baseline instead of an impression.
- From slice 1 there is something to show: kill the worker, and continue without loss.
- The path without AI is proven, so a provider outage is a degraded mode and not a new feature.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| AI first | AI is visible early | Nothing proves that its suggestions are written correctly |
| Layer by layer | Each layer is finished once | The first complete run comes late, and wrong assumptions with it |

Costs that we accept:

- Two slices without any AI to show.

## How we check it

Slice 1 records the rule-only score.

## Reconsider when

Not planned.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
Coaequo is a governed migration/reconciliation workflow, not an AI chatbot. The deterministic identity/authority/approval/dispatch ledger is the correctness boundary and a rules-only comparison baseline for model utility. Starting with AI suggestions could improve visual demo speed while hiding incorrect writes and lacking an oracle; implementing layers horizontally would postpone the actual end-to-end integration; a thin vertical slice forces source, approval, real target and readback failure evidence before broadening entities. Keep S01→S02 deterministic foundation before S03, with independently deployable Direct/Replay and later optional Vectigal, not a gateway dependency or premature semantic cache.

**Costs and failure limits.** Building durable core first delays visible AI and can overinvest in framework work; constrain each slice to actual synthetic user workflow and independently expected outcomes. The 100k migration is operational accounting, not an AI score or proof of real business rules. No unsupported/destructive target effects (merge/deactivate/clear), auto-approval or AI target writes. Owner-specific source authority/timezone/progress/threshold decisions remain conservative synthetic examples until confirmed; S02 typed dependency and policy successor gates must land before new writes.

**Evidence and gate.** [S01](../runbooks/slice1-verification.md) has real 10k and 100k deterministic learner evidence including renewal/recovery; [S02](../runbooks/slice2-verification.md) explicitly marks only T01–03 foundations passed with V2 dispatch closed. The S03 planned assessment must freeze portable independent dev/held-out families, exercise actual app mapping rules and measure M1 baseline before comparing AI suggestions/abstention, quality, cost and latency; current draft dev cases are not an evaluation score. No paid model or live AI tests have run. T04–T09 real multi-entity journey and failure tests remain pending. Reconsider the sequence only if an independently useful AI experiment can run read-only against frozen fixtures without weakening current core gates; avoid claiming early experiments as acceptance or introducing heavy infrastructure without an actual measured need.
