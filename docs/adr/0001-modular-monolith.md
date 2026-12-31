# 0001: One codebase, two processes

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

The system has interactive requests and long background work. They need to scale and fail separately. One person builds it.

## Decision

- Build a modular monolith with one PostgreSQL database.
- Run it as two processes: an API and a worker.
- Give each module its own namespace and database schema. Architecture tests check who may use whom.
- Two dependencies are forbidden: Intelligence to Execution, and Execution to Intelligence.

## Advantages

- A plan, its approval, and its audit event change in one local transaction.
- A crashed or overloaded worker does not take down the workbench.
- The rule "AI cannot write to the target" is a failing build, not a convention.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Microservices per module | Independent releases and scaling | Needs distributed transactions or sagas for steps that must be atomic, with no team that benefits |
| One process | Simplest to run | A migration competes with web requests, and killing a worker cannot be shown without killing the site |
| One project per module from the start | The compiler enforces boundaries | More ceremony than two processes need. We move there if tests prove too weak |

Costs that we accept:

- Both processes are released together.
- A slow query in one module can affect all of them.

## How we check it

Architecture tests in slice 1, including one deliberate violation that must fail.

## Reconsider when

One module needs a different release rhythm or a different resource profile, shown by measurement.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
The observed bottleneck is coordinated correctness, not deployment topology: plan, approval, effect ownership, attempt and audit require one PostgreSQL transaction. API and worker are separate executables over `Coaequo.Modules`; worker-only composition registers the target writer. The synthetic target is a separate process to exercise an actual remote failure boundary, not evidence that application modules should be services. A single process would be the cheapest deployment but loses failure isolation; separate module assemblies retain one deployment/transaction and would add compiler-checked dependency boundaries; per-domain services would additionally require service contracts, distributed failure handling and independent releases. Retain the current monolith with two app processes until dependency or resource evidence warrants the narrower change.

**Costs and failure limits.** Shared PostgreSQL, schema migrations and application releases still couple modules; an overloaded worker can exhaust shared DB capacity even if the API process survives. C# namespaces and `internal` in one assembly are not a security boundary. Architecture tests and worker-only DI cannot sandbox arbitrary code. Use scoped repository contracts, bounded pools, the durable dispatch authorization/identity guard, and independently reviewed migrations rather than assume isolation. [ADR 0041](0041-scoped-work-admission.md) and [ADR 0043](0043-module-boundary-proof.md) refine the accepted direction.

**Evidence and gate.** [S01 verification](../runbooks/slice1-verification.md) records four architecture cases in the 82 distinct native passing tests: known-bad direct/transitive/body-only dependencies, actual composition and API-versus-worker capabilities. There was no Intelligence module, so the full AI tool/registry transitively read-only closure and AI-off operation under provider failure are S03 gates, not already proved. S02 T01–03 foundations preserve this separation ([evidence](../runbooks/slice2-verification.md)); full S02 execution and later capacity proof are pending. Reconsider separate assemblies first if prohibited dependencies repeatedly escape static/DI tests or module ownership becomes hard to review. Reconsider services only for measured independent resource/release demand after specifying transaction and recovery boundaries; S09 1/2/4-worker trials and pool/queue age evidence precede such a decision.
