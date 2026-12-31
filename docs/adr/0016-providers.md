# 0016: OpenAI and Anthropic, chosen by measurement

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 3

## Context

A second provider is needed for fallback, and to prove that the code does not depend on one. Models change every few months.

## Decision

- Support both providers through their official .NET packages.
- Choose the model for each purpose with the evaluation set: the cheapest one inside the quality limit.
- Start with one small model of each provider: `gpt-6-luna` and `claude-haiku-5-5`, which Tollgate has already been tested with.
- Pin model names in configuration. A change needs an evaluation run.

## Advantages

- An outage of one provider does not stop AI suggestions.
- The choice is a table of numbers in the repository, not a preference.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| One provider | Half of the testing | No fallback, and the claim of independence would be untested |
| Only a local chat model | Free and private | Quality for tools and structured output depends on hardware that visitors may not have. It can be added through the same interface |
| Many providers | Broader claim | Each needs its own tests, and Tollgate already covers routing |

Costs that we accept:

- Two accounts and two sets of behaviour. For example, Anthropic models can refuse sampling settings that OpenAI models accept.
- An answer from the fallback can differ in quality, so each proposal shows its model.

## How we check it

Both run the same evaluation in slice 3, with a fixed spending limit for each run.

## Reconsider when

A model is retired, or another passes the same evaluation at a lower cost.

## Retrospective review (2026-12-31; explanatory, not a new decision)

The named models and packages are historical trial candidates, not current availability, pricing, retirement or parity claims. Selection is per purpose (mapping, tool use, explanation), not a universal best model. One provider reduces testing but leaves portability unproven; two adapters reveal assumptions and allow separately authorized direct-mode fallback. Supporting many untested providers spreads safety work.

Pin actual deployment identifier/revision, capability contract, adapter version and observed price/usage rules before testing. Same frozen bilingual cases, rules-only/replay baselines, independently authorized spend, dangerous proposals and abstention, exact correctness, p95, cost including missing/unknown usage and failure behavior. An inexpensive unsafe result is ineligible. Test outage, key revoke, incompatible option, partial stream and model change between steps. [0044](0044-vectigal-control-ownership.md) makes gateway upstream fallback/accounting authoritative; no hidden direct fallback.

**Evidence:** Coaequo provider quality/cost ranking and live compatibility trial NOT RUN; S01 did not call a live model. Actual model choice remains pending S03 measurement. Reconsider at verified retirement, capability drift or better measured eligible quality/cost, with a new pinned configuration and preserved old proposal provenance.
