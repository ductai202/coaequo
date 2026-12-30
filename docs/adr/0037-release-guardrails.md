# 0037: Gated AI rollout, operation runbooks and rollback

- Status: Proposed
- Date: 2026-12-30
- Needed in: slice 1 CI/core invariants, slice 3 AI gates, slice 9 full operations

## Context

Benchmarks alone cannot prove recovery, secure boundaries or stable provider behavior. The project simulates operations without claiming real production use.

## Decision

Stage CI and operations per slice; deterministic PR replay without API, fault injection and two-tenant/architecture tests. Separate approved live evaluation against frozen gates. Pin dependencies/model artifacts, scan vulnerabilities/licenses/secrets, generate SBOM; verify actual results and safe artifacts. Version AI config/context/cache/memory/examples; shadow then scoped synthetic canary before broad use. Hard safety failures block release; switches disable optional features/AI by tenant/purpose/route without changing migration core. Preserve incomplete charges/audit, pause integrity-affected execution, roll back to compatible approved configuration/image and tested schema recovery. No automatic external-write rollback. Use bounded telemetry dimensions, no prompt/record/key content. See [operations](../operations.md).

## Advantages

- Reproducible evidence of safety, degradation and recovery.
- Measured AI improvements are separable from durable data correctness.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Deploy every measured gain immediately | Fast | Drift, unsupported outputs, untested failure recovery |
| Build full operating platform before slice 1 | Uniform | Scope and complexity before viable core |
| Always live evaluate in CI | Real provider freshness | Cost/credentials/flakiness, not deterministic |

Costs that we accept: release gate and rollback exercise; operator-owned limits require approval rather than guesses.

## How we check it

P46–P52, P30–P35, P7/P20/P38/P48; replay fixtures without keys, attack gate, SBOM and scans, canary rollback/kill switch while core continues, privacy marker tests, runbook exercises and measured report. Verify stale local epoch is not remote fence; park non-idempotent uncertainty until old dispatcher and in-flight commit proven impossible. Local reservation gate is not remote actual-cost guarantee: record overrun and pause affected calls.

## Reconsider when

Measured baseline or synthetic canary cannot exercise the relevant risk; expand test scenarios before any real deployment.
