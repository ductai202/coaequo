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
