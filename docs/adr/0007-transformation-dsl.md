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

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
A bounded typed pipeline is easier to review and reproduce than executable code when AI proposals later enter the mapping screen. A fixed allowlist still produces semantically wrong values if authority, null semantics or identity are wrong: output validation and human decision are separate gates. Hard-coded per-entity code is simplest for a known schema but makes source variation a deployment concern; an expanded declarative expression grammar gives more flexibility but enlarges type-checking, parsing, resource-bounds and injection surface. Continue to add only concrete typed operators with deterministic semantics and explicit failure reason; never pass model text through SQL/C# evaluation, generic expression compilation, or a target writer.

**Costs and failure limits.** Preserve missing/null/empty/placeholder distinctions; reject unknown/unsafe op, malformed parameters, loss of leading zeroes, ambiguous date, unsupported source authority and identity-changing transformation. Map/version, snapshot content/schema, source identity and policy belong in the immutable approval digest. A valid transformation is not approval, target authority or evidence of current target version. S02 synthetic learner/course/enrollment identities, field authority, unresolved owner and progress are separate typed validators; parent reference lookup must produce a typed reference or Blocked, not an arbitrary string ID. [ADR 0045](0045-multi-entity-execution-contract.md) extends this contract.

**Evidence and gate.** S01 deterministic learner mapping and value-trace comparisons are recorded in [S01 verification](../runbooks/slice1-verification.md). T01 typed CSV provenance and T02 27/27 pure identity/ownership cases after stale-key fix support the foundation; T03 conflict receipts do not mutate mappings ([S02 evidence](../runbooks/slice2-verification.md)). V2 bundle mapping/dependencies and S03 model-produced pipelines are not yet accepted. Property/golden tests should cover repeated deterministic output and canonical hashes, invalid/unrecognized operator, length/complexity bounds, source version/policy drift, and expected sample values independent of implementation. Reconsider a new operator only after representative unresolved mapping examples and an oracle demonstrate expressiveness need; review semantic, privacy and performance cost before adding it.
