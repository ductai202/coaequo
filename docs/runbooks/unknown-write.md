# Unknown target write and effect ownership

**Status: operator runbook draft for Slice 1.** The simulator exposes both target modes and a synthetic fault-control surface; this guide does not establish that an end-to-end worker recovery drill passed. Record the actual integration test report before using any claim in a demo. Do not use synthetic fault controls on a real target.

## Recognize the incident

A target call may have committed even if the caller timed out, was canceled, lost a response or died. A local lease only fences conditional local updates; it cannot prevent an old dispatcher from subsequently calling an unfenced remote system. A record missing from a read can still arrive after the query. The simulator exposes `/sim/v1/{slug}/capabilities` behind namespace authorization; the response includes physical namespace, identity revision (`sim-learner-v1`), idempotency and retention, atomic preconditions and absence proof. It has `AbsenceProvesNoInFlight: false`. Do not infer runtime capability from a route label or from yesterday's configuration.

## Operator sequence

1. In the affected tenant run, select the held/Sending/Unknown item and pause new admission/dispatch for the affected scope. Preserve the operation and the exact previously approved record. Platform admin can park via the restricted lifecycle control but cannot impersonate the tenant, resolve the business outcome, change approval or resend.
2. Inspect only authorized scoped evidence: canonical target namespace/identity (aliases must resolve to same physical workspace), immutable logical effect ID and stored outbound payload digest, expected target version/absence, fixed idempotency key, prior dispatch/conditional lease epoch, receipt and read-back evidence, approval/policy/version. Keep safe references and timestamps; do not paste learner values, tokens, connection strings or raw responses into incident logs.
3. Keep the durable arbitration owner while any uncertainty or future stale dispatch/late commit exists. A second independent plan or child plan for the same target identity cannot send; an idempotency key for effect A does not fence a different effect B. Distinguish "observed effect" from proof that future conflicting effect is impossible.
4. Use a bounded authorized read-back. Verified matching effect plus authoritative evidence and no remaining conflicting future write may permit terminal resolution; divergent/multiple/missing/unknown results are typed mismatches or Unknown, not success. For idempotent target, replay only the *same* fixed effect/key/digest/payload within the verified retention contract and current approval/authorization, never a regenerated key. A negative lookup, expired key, elapsed wait or lease expiry alone does not authorize non-idempotent retry. Non-idempotent replay requires authoritative absence AND proof no earlier in-flight call can commit AND proof old sender cannot dispatch, or equivalent effective verified remote fence/atomic precondition. If any proof is missing, park Unknown with evidence. Do not ask the operator to override proof.
5. Audit the evidence and decision; if unresolved, the run cannot be Completed and may be PartiallyCompleted with explicit unknown item. Retain effect ownership through pause/cancel/terminal/restart, new plan, retention and recovery. Reconcile identity, typed fields and reference values, not only row totals. A forced late duplicate is an incident, never silently repaired. Fresh scoped plan/validation/approval is mandatory for a legal later effect or selected repair; unresolved ownership still prevents dispatch.

## Disposable synthetic drill

In a local test environment, run the current simulator test class:
```powershell
$env:DOCKER_API_VERSION = '1.43' # only for older compatible daemon if required by Testcontainers; see local-development
dotnet test --project tests/Coaequo.IntegrationTests/Coaequo.IntegrationTests.csproj -- --filter-class '*TargetContractTests'
```
The simulator supports Development/Testing-only, separately authorized fault controls under `/_faults/v1/{slug}`. Exercise only through test harness, never attach to an unrelated process, environment or real workspace. Synthetic controls include hold before commit, commit then disconnect, hold after commit then disconnect, hidden commit/read visibility delay and separate stats. Avoid direct manual writes to the target as an "operator workaround". Confirm capability, deliberately create lost acknowledgment, inspect authorized synthetic target/readback and recorded effects, verify no duplicate effect in idempotent same-key contract and no false absence inference in non-idempotent mode.

The core acceptance additionally requires real worker/DB/target tests (P6-P9/P48/P49/P61-P63) including old worker suspended after final lease check and new independent plan races, late effect possibly arriving after negative lookup, separate physical target scopes, exact payload digest/approval binding and effect ownership across terminal plan. Until those exact tests pass, simulator tests alone are insufficient proof.

Record evidence: date/time, synthetic environment/versions, input/target mode/retention, fault boundary, expected vs actual writes and distinct logical effects, durable item/owner state, proof used, read-back identity/value/reference comparison, audit references and test command/result. Stop if unexplained items, stale owner release, unauthorized effect, potential duplicate, inconsistent capability or leaked protected data. Do not reset DB/queue/arbiter, delete the intent or resend blindly.

References: [migration execution](../migration-execution.md), [production safety](../production-safety-contract.md), [ADR 0036](../adr/0036-uncertain-outcome-refinement.md), [ADR 0040](../adr/0040-target-effect-arbitration.md), [operations](../operations.md).
