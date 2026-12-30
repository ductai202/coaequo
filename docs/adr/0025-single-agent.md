# 0025: One agent, and an experiment with two

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 6

## Context

Several agents are popular. They cost more, and are harder to follow and to limit.

## Decision

- Use one investigator in the product.
- Test one alternative: a second agent that looks for errors in the conclusion.
- Change the product only if accuracy improves clearly for its additional cost.

## Advantages

- One conversation to read when something is wrong.
- A result about multi-agent systems with numbers, whichever way it goes.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Several specialists with a coordinator | Fits large tasks | An investigation needs at most a dozen reads |
| No experiment | Less work | The choice would be an opinion |

Costs that we accept:

- The experiment may add nothing to the product.

## How we check it

Same cases, three repetitions, and a published report in slice 6.

## Reconsider when

Investigations become much larger.
