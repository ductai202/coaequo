# 0043: Prove read-only AI capability at composition

- Status: Proposed refinement; owner approved review correction, detailed plan awaiting implementation authorization.
- Date: 2026-12-30
- Needed in: slices 1, 3.

## Context and decision
ADR 0001/0018 keeps one modular monolith. A shared assembly's internal visibility does not enforce namespace separation. Require known-bad architecture fixture, real static dependency checks and actual DI/tool-transitive capability checks; core works AI-off. Keep narrow read-only contracts; no generic repository/service locator or target write capability in AI. See [contract section 4](../production-safety-contract.md#4-module-boundary-evidence-s01s03).

## Alternatives and trade-offs
Separate module assemblies offer compiler boundaries and may be warranted if checks are fragile; separate services add distributed coupling and are not justified now. Static and composition tests cannot sandbox arbitrary malicious in-process code; current runtime authorization and write fences still required.

## Tests and reconsideration
P68/T41: known-bad/direct/transitive fixture, registry and DI actual closure, migration with AI absent/unavailable. Measure dependency drift and maintenance burden; split assemblies before considering services.
