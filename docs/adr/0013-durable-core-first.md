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
