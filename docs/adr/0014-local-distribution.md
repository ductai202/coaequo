# 0014: Run locally, with recorded AI answers

- Status: Accepted by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

Other people should be able to try the project without an account, a key, or cost. A public site would need protection from strangers and a monthly budget.

## Decision

- One Docker Compose command starts everything with sample data.
- Without an API key, the AI steps of the sample scenario replay real answers that were recorded earlier. The interface says so on each of them.
- A request without a recording fails with a clear message. Nothing is invented.
- With a key, the same screens call the real model.

## Advantages

- Anyone can follow the whole scenario free of charge.
- The demonstration does not depend on a provider being available.
- CI uses the same mechanism.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Public website | No installation | Needs hosting, abuse protection, data cleanup, and cost limits. It is planned later as separate work |
| Key required | Always real answers | Most visitors would stop there |
| Fake answers written by hand | Easy | Would show quality that no model delivered |

Costs that we accept:

- Replay only covers the sample scenario.
- Recordings must be renewed when prompts change.
- The first start downloads a model file for embeddings.

## How we check it

CI starts the demonstration without network access to any AI provider and walks through it.

## Reconsider when

Public hosting starts. It then needs: separate throwaway tenants, automatic cleanup, limits per visitor, a hard AI budget, and a new review of the threat model.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
A local, deterministic, synthetic demo reduces cost/privacy/availability dependency and exposes how the API, worker, PostgreSQL, S3, broker, Dex and simulator interact. Compose is the practical baseline; an always-online public instance reduces onboarding friction but creates abuse, isolation, cleanup, secret and spend risks; a mandatory live key yields realistic model output but prevents offline/repeatable CI; recorded/replay responses can demonstrate the exact reviewed contract, not generalize to unsupported prompts. Keep replay explicit and fail closed on missing/incompatible recording; an illustrative fixture is not a measured live-model result. Direct provider and optional Vectigal routes later remain independently runnable per [ADR 0044](0044-vectigal-control-ownership.md). No automatic cross-mode fallback or hidden paid call.

**Costs and failure limits.** Local startup depends on compatible images, CPU/RAM/disk, storage and readiness; Compose is not HA or a production deployment. Subsequent cached startup is not the same as an offline first image download. Credential generation and CI smoke setup must be narrow, masked and ignored; no raw fixture/backup logs with secret keys. Runtime readiness must pin actual migration version, broker degraded status and capability prerequisites, not just process liveness. Resource guard interruptions, approval expiry and safe resume are expected; do not wipe preserved DB/object data to make a benchmark green. Local backup/upgrade proves continuity, not disaster recovery. Recordings/versioned prompts/context/models are future inputs, not proof that any real answers are currently available.

**Evidence and gate.** [S01](../runbooks/slice1-verification.md) records baked local images, actual independent Dex sessions and synthetic 100k verification, hosted CI including 3 credentialed browser smokes after narrow generated-variable handling and prior storage-fixture fixes. Some host memory/cooling pauses occurred; no universal hardware/SLA claim. [S02 T01–03](../runbooks/slice2-verification.md) ran disposable PG/S3 and focused mock/browser tests; not full S02 Compose journey. Replay provider registry, offline recording hit/miss test and model artifact/hash validation are S03–04 pending; initial target/demo core currently has no AI step. S09 release artifact/SBOM/Helm/backup restore and protected pilot gates remain open. Reconsider public hosting only after the owner approves a budget and data/tenant cleanup, identity and rate/cost controls, recovery/quarantine proof, and a scoped synthetic canary. Reconsider minimal local profile if measured install friction/resource pressure demands it, while keeping full integration CI and safety evidence.
