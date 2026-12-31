# Coaequo

**AI-assisted data migration and reconciliation workbench for enterprise learning systems.**

Coaequo is designed to help teams move data between learning and training management platforms, resolve ambiguous records, and verify what arrived at the destination. Instead of relying on one-off scripts and spreadsheets, it brings mapping, evidence, approvals, execution, and reconciliation into a single reviewable workflow.

> **Project status:** Phase 1.4 design and Phase 1.5 planning are approved. Slice 1 implements the local, synthetic CSV learner path with no AI calls: import and profile, deterministic mapping, plan validation, independent approval, durable execution, and reconciliation. Local synthetic verification includes full 10,000-row and 100,000-row migration accounting: 96,954 eligible 100k rows applied and matched, 3,046 held by rules, zero missing, changed, duplicate or unknown outcomes. The 100k run recovered from expiry after 62,369 writes via independently renewed approval, preserving historical provenance; the original execution/reconciliation report and a separate read-only trace verification together establish the result. [Hosted CI passed](https://github.com/ductai202/coaequo/actions/runs/52880839634) on commit `5625c4b`: 82 native tests, 30 controlled Playwright browser tests, 6 Vitest tests, 3 actual synthetic-stack Playwright tests, locked build, license/privacy checks and SBOM upload. No production deployment, customer data, or production SLA is claimed. See the [Slice 1 evidence and remaining gates](docs/runbooks/slice1-verification.md). The 31 Dec post-Slice 1 review refined the [next-slice plans and preflight](docs/superpowers/plans/00-post-slice1-gates.md); Slice 2 is in development: [T01–T03 and T04-A](docs/runbooks/slice2-verification.md) passed their focused local synthetic gates; T04-B bundle validation is in development, with V2 approval and app dispatch disabled. No complete multi-entity acceptance yet. See the [ADR review](docs/adr/review-2026-12-31.md), [staged migration decision](docs/adr/0048-staged-multi-entity-migrations.md), and [SQL-first decision](docs/adr/0049-sql-first-state-and-ef-migrations.md).

## What Coaequo is designed to do

| Capability | Intended outcome |
| --- | --- |
| Profile source datasets | Identify schemas, nulls, duplicates, candidate keys, and data-quality problems from versioned snapshots. |
| Map and transform | Apply explicit transformation rules first; use AI to suggest mappings for ambiguous fields, with supporting evidence. |
| Investigate discrepancies | Surface conflicting records and relevant policy citations through bounded, read-only investigation. |
| Validate and approve | Preview impact, hold invalid records, and bind independent approval to the exact validated plan. |
| Execute and recover | Run resumable batches, track outcomes, and reconcile uncertain external writes instead of blindly retrying them. |
| Reconcile and audit | Compare record identities, field values, and references; trace each changed value back to its source, rule, and approval. |
| Supervise the platform | Inspect tenant, account, job and health metadata across workspaces; manage scoped provider policies and audited lifecycle actions without exposing learner data or credentials. |

Slice 1 is learners only, against a simulated target. Courses, enrollments, learning progress and provider controls belong to later slices. The approved design covers 21 screens; Slice 1 implements the relevant learner and platform views in English and Vietnamese.

The architecture review approved design corrections, not implementation: cross-plan target-effect arbitration, explicit target namespaces, tenant-fair work admission, broker-degraded PG recovery, least-privilege scoped discovery, and a backup/PITR recovery quarantine before any real pilot. [Production safety contract](docs/production-safety-contract.md) defines the invariants and the evidence each release must provide; the [local verification record](docs/runbooks/slice1-verification.md) separates checks that ran from those still open.

## Workflow

```mermaid
flowchart LR
    A["Connect & profile"] --> B["Map & investigate"]
    B --> C["Validate plan"]
    C --> D["Human approval"]
    D --> E["Execute batches"]
    E --> F["Reconcile & audit"]
    C -->|Issues found| B
```

**AI proposes. People approve. Deterministic code validates and executes.** AI can suggest and explain, but cannot publish a mapping, approve a plan, or write to a target. The migration path is designed to remain functional with AI disabled.

## Planned architecture

A modular monolith in C#/.NET, deployed as an API and background worker. PostgreSQL holds durable work state; RabbitMQ signals work via CAP. The backend owns AI orchestration, local ONNX inference, and access to source and target systems.

```mermaid
flowchart LR
    UI["Angular workbench"] --> API["ASP.NET Core API"]
    API --> DB[("PostgreSQL + pgvector")]
    API --> MQ["RabbitMQ / CAP"]
    MQ --> W[".NET worker"]
    W --> DB
    API --> OBJ[("Object storage")]
    W --> OBJ
    W --> SRC["Source connectors"]
    W --> TGT["Target simulator / adapter"]
    W --> ONNX["Local ONNX inference"]
    W --> AI["Provider-neutral AI"]
    AI --> LLM["Model providers"]
    AI -. optional .-> TG["Tollgate AI"]
    TG -.-> LLM
```

- **Application:** .NET 10, ASP.NET Core, Angular, EF Core, Npgsql/Dapper, OpenID Connect.
- **AI and retrieval:** Microsoft.Extensions.AI, Microsoft Agent Framework, structured output, scoped RAG with hybrid search and reranking, local ONNX embeddings, bounded read-only tools and MCP. Context assembly and budget controls are explicit; human-reviewed precedents are candidates, not automatic decisions.
- **Durability:** PostgreSQL-backed claims and leases, transactional outbox via CAP, idempotency where supported, attempt history, and record-level reconciliation.
- **Platform controls:** metadata-only platform administration, controlled provider/model registry, credential references, explicit tenant routes and versioned rollout/rollback. Tenant admins select within the permitted policy; AI jobs pin an eligible config, and provider change does not change business approval.
- **Delivery and observability:** Docker for local development, later Kubernetes delivery, OpenTelemetry, Prometheus and Grafana.

Direct model access and recorded replay are planned alongside optional **Vectigal** integration (formerly Tollgate AI; compatibility route identifier `tollgate` remains). Coaequo owns direct provider settings and application-specific context, safety and evaluation; Vectigal alone owns its upstream provider deployments, monetary billing and provider resilience. Neither a model provider nor Vectigal is required for the deterministic core. See [control ownership](docs/adr/0044-vectigal-control-ownership.md). See [architecture](docs/architecture.md) and [decision records](docs/adr/README.md) for boundaries and trade-offs.

## Development roadmap

Development is organized into testable vertical slices, with the durable migration path built before AI.

| Stage | Planned milestones |
| --- | --- |
| Durable core (1–2) | CSV learners from import to reconciliation; worker recovery, courses, enrollments, conflicts, approvals and minimal platform directory. |
| AI assistance (3–5) | Evaluated mapping suggestions, scoped policy retrieval, bounded conflict investigation and versioned direct/replay provider controls. |
| Integrations (6–8) | Read-only MCP tools, optional Tollgate and delegated tenant routes, additional connectors, learning progress and certificates. |
| Operational hardening (9) | Release gates, deployment, platform health dashboards, recovery drills and measured scale tests. |
| Optional (10) | Incremental synchronization. |

Quality gates are part of each slice: locked dependencies, deterministic tests without paid model calls, fault injection, security boundaries, and portable evaluation cases with expected outcomes and explicit rules. The hosted Slice 1 CI verifies a bounded synthetic workflow; the separate local 100k evidence establishes synthetic end-to-end accounting, not production-scale throughput. See [roadmap](docs/roadmap.md), [evaluation design](docs/evaluation.md), and the [failure catalogue](docs/migration-execution.md#failure-catalogue).

## Repository layout

| Path | Intended contents |
| --- | --- |
| `src/` | .NET API, worker, modules, target simulator, synthetic data generator |
| `web/` | Angular workbench |
| `tests/` | Unit, integration, architecture, browser, and failure-injection tests |
| `evals/` | Portable evaluation datasets and rule manifests |
| `benchmarks/` | Batch and load benchmarks |
| `deploy/` | Local Docker and later deployment/observability configuration |
| `docs/` | Product, engineering, and architecture decision documents |

## Getting started

Run the synthetic stack with Docker and PowerShell. Startup uses local, generated Dex credentials and no provider key.

```powershell
# Run the first line once to generate a new local synthetic environment.
pwsh ./deploy/scripts/new-local-config.ps1 -EnableSyntheticDispatch
docker compose --env-file deploy/.env -f deploy/compose.yaml up -d --build
```

Open the local workbench at [http://localhost:5080](http://localhost:5080). Keep generated credentials in the ignored local configuration; never commit or share that file. Without the opt-in dispatch switch, the synthetic worker will not send learner writes. See the [local development runbook](docs/runbooks/local-development.md) for setup, safe shutdown, and test commands.

## Design documentation

The design documents explain the approved workbench baseline, proposed architecture extensions and staged delivery. Approval of the design does not imply that the features, evaluation gates or operational guarantees have been implemented or verified.

| Topic | Read |
| --- | --- |
| Product and scope | [Requirements](docs/prd.md) · [Business rules](docs/business-rules.md) · [Design overview](docs/superpowers/specs/2026-12-27-coaequo-design.md) |
| System and workflow | [Architecture](docs/architecture.md) · [Domain model](docs/domain-model.md) · [Workflows](docs/workflows.md) |
| Execution and safety | [Migration execution](docs/migration-execution.md) · [Threat model](docs/threat-model.md) · [Operations](docs/operations.md) |
| AI engineering | [AI design](docs/ai-design.md) · [Retrieval](docs/rag-design.md) · [Context engineering](docs/context-engineering.md) · [Evaluation](docs/evaluation.md) |
| Platform administration | [Platform console and AI provider control](docs/platform-administration.md) |
| Delivery and decisions | [Roadmap](docs/roadmap.md) · [Implementation plans (planning baseline)](docs/superpowers/plans/README.md) · [Architecture decision records](docs/adr/README.md) |
