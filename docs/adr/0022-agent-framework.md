# 0022: Agent Framework inside our own limits

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 5

## Context

Investigating a conflict takes several steps, and which record to read next depends on what was found. The loop must be bounded.

## Decision

- Use Microsoft Agent Framework for the agent, its tools, and its session.
- Our code around it enforces tool calls, time, tokens, and scope.
- Build the plain loop on `IChatClient` first. It is small and serves as the comparison.
- Keep the framework only if it passes the same tests and removes code.

## Advantages

- A stable 1.x release under MIT, built on the same `IChatClient`.
- Limits do not depend on settings or defaults of the framework.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Plain loop only | Full control, few hundred lines | May well be enough. The trial decides, and the framework has to justify itself |
| Semantic Kernel agents | Mature | Its successor is Agent Framework |
| Fixed workflow without an agent | Predictable and cheap | Kept as a baseline. It reads the same records for every case, needed or not |

Costs that we accept:

- The framework changes quickly. It stays behind one interface, with a pinned version.
- Through Tollgate, the reasoning of Anthropic models is lost between tool calls. Slice 7 measures the effect.

## How we check it

All three variants run the same cases: accuracy, cost, and time.

## Reconsider when

The framework makes limits or restarts harder than the plain loop.
