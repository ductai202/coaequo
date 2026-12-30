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
