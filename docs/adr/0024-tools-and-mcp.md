# 0024: One set of read-only tools, also over MCP

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 6

## Context

The investigator needs tools from slice 5. Other AI clients should be able to use them, without a second and weaker set of rules.

## Decision

- Write each tool once, as a normal class with typed input and output.
- Tenant, user, and case come from the server, never from the model.
- Expose the same classes with the official MCP SDK for C#, over HTTP with sign-in.
- Offer no tool that writes, approves, or starts anything.

## Advantages

- A security fix applies to both.
- An external client shows that the integration is open, not built for one demonstration.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| MCP inside the application too | One protocol everywhere | A network protocol between two parts of one process adds failure modes for nothing |
| Separate tools for MCP | Can fit outside clients better | Two places for authorization |
| No MCP | Less work | It is the common standard for connecting AI clients to systems |

Costs that we accept:

- The protocol and SDK change quickly. Slice 6 checks the current version first.
- An external client sends results to its own model. A tenant must allow this explicitly.

## How we check it

The same access tests run through both ways.

## Reconsider when

A write tool is requested. That needs its own ADR and threat review.

## Retrospective review (2026-12-31; explanatory, not a new decision)

One typed domain implementation aligns checks across internal and external transports. Network authentication alone does not authorize a specific learner, policy or historical reconciliation run. MCP is a read-only transport over narrow scoped contracts, not generic SQL/files/repository/service-locator tools. Model cannot choose actor, tenant or case authority or convert read to approval/effect.

[0046](0046-retrieval-activation-and-immutable-facts.md) requires immutable fact packets by explicit run/effect/attempt and actual approval; latest state is not a historical fact. Recheck grant and retention on each call, reconnect and reused artifact. External client may transfer content to its model, requiring explicit entitlement/data policy; platform metadata role does not authorize case payload. Audit typed tool name, scoped opaque refs and outcome, not raw content or secrets.

**Trial:** pin supported SDK/protocol/auth contract, test internal/MCP parity on two tenants/runs, stale/revoked/expired grant, malformed/oversized args, invented tool/fact IDs, held/unknown and wrong approval. Zero business mutation capabilities; known-bad/static/actual composition proof per [0043](0043-module-boundary-proof.md). **Evidence:** MCP server/auth and external client compatibility NOT RUN; S06 pending. A write tool is a material change needing separate threat review/ADR and approval.
