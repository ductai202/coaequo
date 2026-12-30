# Architecture decision records

Each record states the decision, its alternatives, what we give up, how we check it, and when to reconsider it. Copy [0000-template.md](0000-template.md) to add one.

**Accepted** means the developer chose it. **Provisional** means the developer approved the design for now. **Proposed** means it waits for approval. Nothing is implemented yet. An accepted record is not rewritten: a later record replaces or refines it. ADRs 0032–0039 are proposed extensions dated 2026-12-30; ADR 0035 refines the dataset-language assumption of 0027, and 0036 refines the uncertain-write retry condition of 0006. Earlier accepted/provisional documents stay historical; new stricter behavior awaits developer approval.

## System

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0001](0001-modular-monolith.md) | One codebase, two processes | 1 | Provisional |
| [0002](0002-dotnet-10.md) | .NET 10 instead of .NET 11 | 1 | Provisional |

## Execution

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0003](0003-work-in-postgresql.md) | PostgreSQL owns the work, RabbitMQ only announces it | 1 | Provisional |
| [0004](0004-cap-outbox.md) | CAP for messages and the outbox | 1 | Provisional |
| [0006](0006-uncertain-writes.md) | Record the intention first, then resolve what is uncertain | 1 | Provisional; proposed refinement 0036 |
| [0036](0036-uncertain-outcome-refinement.md) | No blind non-idempotent retry without authoritative proof | 1 | Proposed |

## Data

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0005](0005-ef-core-and-sql.md) | EF Core for state, plain SQL for bulk work | 1 | Provisional |
| [0007](0007-transformation-dsl.md) | A small fixed set of transformations | 1 | Provisional |
| [0009](0009-snapshot-storage.md) | Raw files in object storage, rows in PostgreSQL | 1 | Provisional |

## Security

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0008](0008-tenant-isolation.md) | Separate tenants in the application and in PostgreSQL | 1 | Provisional |
| [0010](0010-sign-in.md) | OpenID Connect with a session on the server | 1 | Provisional |
| [0011](0011-approval-binding.md) | An approval covers exact content | 1 | Provisional |

## Interface

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0012](0012-angular-workbench.md) | Angular for the workbench | 1 | Provisional |

## Delivery

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0013](0013-durable-core-first.md) | The durable core before AI | 1 | Accepted |
| [0014](0014-local-distribution.md) | Run locally, with recorded AI answers | 1 | Accepted |

## AI

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0015](0015-model-access.md) | Microsoft.Extensions.AI for every model call | 3 | Provisional; proposed clarification 0032 |
| [0016](0016-providers.md) | OpenAI and Anthropic, chosen by measurement | 3 | Provisional |
| [0017](0017-prompts-in-repository.md) | Prompts are files in this repository | 3 | Provisional |
| [0018](0018-ai-proposes-only.md) | AI proposes, and a person accepts | 3 | Provisional |
| [0019](0019-local-embeddings.md) | Embeddings inside the .NET process | 4 | Accepted |
| [0020](0020-retrieval-in-postgresql.md) | Hybrid search in PostgreSQL | 4 | Provisional |
| [0021](0021-reranking.md) | A local reranker, kept only if it helps | 4 | Proposed |
| [0022](0022-agent-framework.md) | Agent Framework inside our own limits | 5 | Provisional |
| [0023](0023-agent-state.md) | Save an investigation after each step | 5 | Provisional; proposed clarification 0032 (unknown billing is not a safe repeat) |
| [0024](0024-tools-and-mcp.md) | One set of read-only tools, also over MCP | 6 | Provisional |
| [0025](0025-single-agent.md) | One agent, and an experiment with two | 6 | Provisional |
| [0026](0026-tollgate.md) | Tollgate as an optional route that both sides understand | 7 | Accepted |
| [0027](0027-evaluation-in-dotnet.md) | Evaluation in .NET, with exact scores first | 3 | Provisional; proposed refinement 0035 |
| [0031](0031-advanced-retrieval.md) | Advanced retrieval, with a switch for each step | 4 | Proposed |
| [0032](0032-context-budget.md) | Deterministic context builder and distinct request, job and tenant limits | 3, 5 | Proposed |
| [0033](0033-domain-memory.md) | Human-reviewed scoped and versioned domain precedents | 4, 5 | Proposed |
| [0034](0034-scoped-cache.md) | Exact scoped candidate cache and optional semantic retrieval seed | 3, 4 | Proposed |
| [0035](0035-portable-evaluation.md) | Portable cases/rules and dev-only curated few-shot experiments | 1, 3 | Proposed |

## Operations

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0028](0028-telemetry.md) | OpenTelemetry, without content | 1 | Provisional |
| [0029](0029-no-redis.md) | No Redis for now | 9 | Provisional; proposed cache scope refinement 0034 |
| [0030](0030-kubernetes-delivery.md) | Compose for people, one Helm chart for clusters | 9 | Provisional |
| [0037](0037-release-guardrails.md) | Offline gates, shadow/canary, operations runbooks and rollback | 1, 3, 9 | Proposed |
| [0038](0038-platform-administration.md) | Metadata-only platform administration and explicit lifecycle scope | 1, 9 | Proposed |
| [0039](0039-provider-control.md) | Versioned provider registry and scoped tenant route policy | 3, 7, 9 | Proposed |

## Architecture-review refinements

| ADR | Decision | Slice | Status |
| --- | --- | --- | --- |
| [0040](0040-target-effect-arbitration.md) | Durable target identity arbitration across plans | 1, 2, 8, 10 | Proposed detailed refinement |
| [0041](0041-scoped-work-admission.md) | Scoped discovery, fair admission and broker degradation | 1, 3, 9 | Proposed detailed refinement |
| [0042](0042-recovery-quarantine.md) | Backup/PITR recovery quarantine and proof-only reopening | 9 | Proposed detailed refinement |
| [0043](0043-module-boundary-proof.md) | Static and composition evidence of read-only AI | 1, 3 | Proposed detailed refinement |
| [0044](0044-vectigal-control-ownership.md) | Mode-aware AI control ownership and observed Vectigal policy | 3, 7, 9 | Proposed clarification of 0026/0039 |

Owner approved the review corrections (0040–0043) and mode-aware ownership clarification (0044) as design refinements and approved publication of the Phase 1.5 planning baseline on 2026-12-30. These proposed detailed decisions retain their implementation and evidence gates; earlier accepted/provisional ADRs remain historical.

## Decided by a trial

These records name a first choice, and a trial at the start of the slice can overturn it: [0009](0009-snapshot-storage.md) (storage server), [0016](0016-providers.md) (models), [0019](0019-local-embeddings.md) (embedding model), [0020](0020-retrieval-in-postgresql.md) (vector index), [0021](0021-reranking.md), [0022](0022-agent-framework.md), [0023](0023-agent-state.md), [0025](0025-single-agent.md), [0031](0031-advanced-retrieval.md), and new proposed [0032](0032-context-budget.md) (model counter and caps), [0033](0033-domain-memory.md) (review benefit), [0034](0034-scoped-cache.md) (semantic candidate experiment OFF unless measured) and [0035](0035-portable-evaluation.md) (few-shot ablation).
