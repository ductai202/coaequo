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

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** Namespace conventions in shared assembly lack compiler capability enforcement; review alone misses direct/body/transitive helpers or generic service lookup and hidden registration. Separate assemblies provide stronger compiler boundary, extra maintenance; separate services/processes add network/auth/retry/distribution. Actual dependency and composition guards in modular monolith detect accidental escape while preserving simple deployment; do not sandbox malicious in-process code. Runtime authorization and worker-owned effect fences remain independent.

**Failure modes and proof.** Direct/transitive/body dependency, registered read contract exposing writer, permissive repository/service locator or MCP/model reaching business mutation: known-bad fixtures fail; check actual registrations/closure and AI-off migration. **Observed:** baseline `DependencyBoundaryTests.cs` includes known-bad fixtures, Platform/Execution actual closure and reader vs worker-only writer; [verification](../runbooks/slice1-verification.md) records 4 architecture among native tests and no-key core. Not evidence for future AI/tool/MCP capability or hostile code confinement. S03/S05/S06 extend static+real DI/tool tests and runtime role/revoke deny. **Revisit:** Repeated dependency drift or reflection escape prompts separate module assemblies before services; process isolation needs explicit threat model and measured requirements.
