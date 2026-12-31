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

## Retrospective review (2026-12-31; explanatory, not a new decision)

A framework trial is not permission to place durable state or authorization inside framework defaults. A plain loop is inspectable; fixed workflows may be cheaper for predictable cases. The framework must remove maintenance work and pass the same typed contract, limit and restart tests. Package maturity, license and provider support above are historical assumptions to verify against the pinned candidate before installation.

App owns lease/checkpoint, per-attempt reservation and current scope/tool eligibility ([0032](0032-context-budget.md), [0043](0043-module-boundary-proof.md)). Framework recovery cannot reset limits/repeat a possibly billed unknown step or offer extra tools. Malformed arguments/exhausted limits yield abstention; no case mutation, generic SQL or hidden retry layer.

**Trial:** fixed workflow, plain loop and framework on frozen synthetic conflicts at matched call/token/time caps; no-answer, poisoned evidence, foreign ref, timeout/cancel/lease loss, stale policy/config/revoke, exactly-once settlement. Compare correctness, unsupported claims, cost, latency, code/capability surface and recovery. Gateway/provider interoperability measured not inferred from alias ([0044](0044-vectigal-control-ownership.md)). **Evidence:** S05 investigator/framework NOT RUN. Reconsider only on measured parity and reduced complexity; plain loop/fixed remains when unavailable or inconclusive.
