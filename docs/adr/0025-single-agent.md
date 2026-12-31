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

## Retrospective review (2026-12-31; explanatory, not a new decision)

A critic may detect contradictions but both agents can share biased or incomplete evidence. Multiple agents increase cost, latency, privacy exposure and ambiguous authority. One bounded investigator is simpler to trace and restart; the optional critic is an experiment, not an approval role.

Use paired cases and matched aggregate job caps (calls/tokens/time/currency), identical allowed evidence/tool scope, recorded model/prompt/config and original three repetitions. Critic flags unsupported claims/abstention only; no unrestricted evidence reads, invented citations, unknown-call retry, revoked scope bypass or case/plan effects. Compare rules/fixed workflow, single-agent and critic, separately grade dangerous claims and no-answer, not average fluency alone. Independent known-good/bad fact packets and held-out families per [0035](0035-portable-evaluation.md), [0046](0046-retrieval-activation-and-immutable-facts.md).

**Gate:** predeclare meaningful correctness gain, matched-cap cost/latency, safety noninferiority and uncertainty across paired repetitions. Any forbidden fact or authority bypass blocks rollout; inconclusive/no benefit/over budget keeps critic off. **Evidence:** investigator/two-agent trial NOT RUN; S05/S06 pending. Reconsider when an observed family defeats one agent and constrained alternative is measured beneficial.
