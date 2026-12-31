# 0017: Prompts are files in this repository

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 3

## Context

A prompt changes behaviour like code does. Tollgate plans its own prompt registry.

## Decision

- Store prompts as text files with a name and version. The build adds a hash.
- Each proposal stores the prompt version that produced it.
- A changed prompt needs an evaluation run before it is merged.
- Do not use the registry of Tollgate.

## Advantages

- Prompt, output schema, parser, and tests change in one review.
- Coaequo works alone.
- Every old proposal can be explained.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Registry of Tollgate | Change and roll out without a release | Coaequo would depend on it, and prompt and schema could drift apart |
| Prompts in the database | Editable in the interface | An untested change could reach everybody |
| Strings in the code | Simplest | Hard to review, compare, and version |

Costs that we accept:

- Every prompt change needs a release.

## How we check it

CI fails if a prompt changes without a new recording.

## Reconsider when

People who are not developers need to change prompts.

## Retrospective review (2026-12-31; explanatory, not a new decision)

Repository text is chosen because template, output schema, parser, DSL and exact assertions can change in one review. A registry is convenient but might deploy a prompt incompatible with the app's parser. The gateway owns routing, not app-specific prompts ([0044](0044-vectigal-control-ownership.md)).

Pin the exact UTF-8 template hash and context-builder/schema/parser revisions in proposal provenance; no actual customer context in public prompt files or recordings. Unknown/missing version yields typed unavailable proposal, never an implicit latest. Rollback chooses a compatible approved image/config and invalidates incompatible candidate caches without rewriting old proposal or migration approval history.

**Gates to run:** one-byte prompt change without checked recording fails CI; old/new schema replay, malformed/truncated output, prompt-injected policy, stale prompt revision. Replay is not live quality; use separate budgeted frozen evaluation ([0035](0035-portable-evaluation.md), [0037](0037-release-guardrails.md)). **Evidence:** S03 prompt version/hash/replay NOT RUN. Non-developer prompt editing remains a material pending change needing a versioned draft/review/activation/rollback contract; no registry dependency or live edit approved by this note.
