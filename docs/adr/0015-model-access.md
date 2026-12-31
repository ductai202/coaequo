# 0015: Microsoft.Extensions.AI for every model call

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 3

## Context

The system calls chat models for several purposes, and calls an embedding model. Limits, telemetry, and caching must not be repeated at each place.

## Decision

- All code depends on `IChatClient` and `IEmbeddingGenerator`.
- One pipeline adds budget, telemetry, cache, and resilience, from the outside in.
- Retries happen in one layer only. The retries inside provider SDKs are off.
- A failed call never blocks the workflow. The field or case goes to a person.

## Advantages

- Changing the provider changes registration, not business code.
- Tests replace the model with a recording or a script.
- It is the common .NET abstraction, so Agent Framework and the evaluation library use the same client.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Provider SDKs directly | Every provider feature at once | Each purpose would be tied to one provider |
| Semantic Kernel | Many ready connectors and plugins | Microsoft names Agent Framework as its successor for agents, and the rest is covered here |
| Our own HTTP client | No dependency | Rebuilds streaming, tools, and schemas for each provider |

Costs that we accept:

- Features that only one provider has are reached through extra options, and must be tested for each.
- Middleware order matters: a cache outside the tenant check could leak data. A test fixes the order.

## How we check it

The same test suite runs against OpenAI, Anthropic, a recording, and a client that always fails.

## Reconsider when

The abstraction hides something that we need.

## Retrospective review (2026-12-31; explanatory, not a new decision)

The choice is an adapter boundary, not an assumption that provider semantics are interchangeable. Direct SDKs simplify provider-specific features but scatter safety and testing; the common interface permits one policy pipeline and replay client. Reject unsupported structured-output, tool or token contracts rather than dropping options silently.

The historical pipeline order is refined by [0032](0032-context-budget.md), [0034](0034-scoped-cache.md) and [0044](0044-vectigal-control-ownership.md). Verify current tenant/purpose/route before cache or dispatch; separate context, job and monetary limits; reserve/settle each attempt exactly once. A timeout after a possibly billed call is unknown, not a free retry. Direct, gateway and replay have different owners for upstream resilience; no automatic gateway-to-direct fallback.

**Gates to run:** adapter parity on bounded structured output/tools and malformed/partial results, 429, revoked binding, duplicate settlement and AI-off/manual continuation. Model metadata without raw content. **Evidence:** [S01](../runbooks/slice1-verification.md) proves deterministic workflow/CI; S03 model middleware and live adapters NOT RUN. Reconsider only a reproducible missing capability via a reviewed adapter extension, not business-code bypass.
