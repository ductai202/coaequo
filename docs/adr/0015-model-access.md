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
