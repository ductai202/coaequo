# 0007: A small fixed set of transformations

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

Mappings change values, and AI will propose some of these changes. Text from a model must never become running code.

## Decision

- Store a transformation as JSON: a list of named operations with typed parameters.
- Only operations in the allowlist exist. No expressions, scripts, or SQL.
- Validate types and run the transformation on sampled rows before a person sees it.

## Advantages

- The worst AI proposal is a wrong value, never code execution.
- The same input always gives the same output, so reconciliation can recompute it.
- A reviewer can read a mapping without knowing C#.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| SQL snippets | Powerful and familiar | An injection path, and impossible to check fully |
| C# scripts or an expression language | Flexible | A sandbox is hard to get right, and reviewers cannot judge the code |
| Hard-coded mappings | Safest | Each customer would need a release |

Costs that we accept:

- Unusual changes need a new operation, with code and tests.

## How we check it

Property tests: every valid pipeline gives the same result twice, and every unknown operation is refused.

## Reconsider when

Several real mappings cannot be expressed.
