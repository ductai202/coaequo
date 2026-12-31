# Architecture

Status: Proposed

## Shape of the system

A modular monolith deployed as two processes from one codebase: an API and a worker. They scale separately but share modules and one database. Splitting further needs an ADR with a measured reason.

## Context

```mermaid
flowchart LR
    user["Engineer, steward,<br/>approver, operator"] --> coaequo["Coaequo"]
    client["MCP client"] -->|read-only tools| coaequo
    coaequo -->|reads| tms["Legacy TMS<br/>files, PostgreSQL"]
    coaequo -->|reads| lms["Legacy LMS<br/>REST API"]
    coaequo -->|reads and writes| nova["NovaLearn target<br/>simulated REST API"]
    coaequo -->|chat, direct route| llm["OpenAI, Anthropic"]
    coaequo -.->|chat, optional route| tg["Tollgate AI"]
    tg -.-> llm
```

## Containers

```mermaid
flowchart TB
    web["Workbench<br/>Angular"] --> api["API<br/>ASP.NET Core"]
    api --> pg[("PostgreSQL<br/>+ pgvector")]
    api --> s3[("Object storage")]
    api --> dex["Identity provider<br/>OpenID Connect"]
    worker["Worker<br/>.NET + ONNX embeddings"] --> pg
    worker --> s3
    api -->|work signals via CAP| mq["RabbitMQ"]
    mq --> worker
    worker --> ext["Source and target systems"]
    worker --> llm["LLM provider,<br/>Tollgate, or replay"]
    api --> otel["OpenTelemetry Collector"]
    worker --> otel
    otel --> prom["Prometheus and Grafana"]
```

The same API exposes a separately authorized platform control path; no extra microservice, no unrestricted tenant-content access. Platform management uses its own metadata projections and current grants. The worker resolves versioned route policy/credentials from controlled references, not arbitrary caller URLs. [Platform administration](platform-administration.md) defines permissions and provider control.

Redis is [not in the first design](adr/0029-no-redis.md). The three routes to a model are described in [workflows](workflows.md#calling-ai-three-routes).

## Components and dependencies

| Module | Responsibility | May use |
| --- | --- | --- |
| Sources | Connectors, snapshots, profiling | |
| Mapping | Rules, transformation DSL, mapping versions; read-only typed link view | Sources, narrow link read contract only (ADR0045) |
| Knowledge | Document ingestion, current scoped retrieval/citations, optional candidate-ID seed cache | |
| Intelligence | Model access, deterministic context builder, prompts/examples, scoped candidate response cache, attempt budgets, agent, read-only tools | Read contracts of Sources, Mapping, Knowledge, Review |
| Review | Conflict cases, approvals, policies, human-controlled precedent promotion/revocation and eligibility | Mapping |
| Execution | Plans, batches, target writes, single authoritative typed entity links and effect arbitration | Sources, Mapping, Review |
| Reconciliation | Comparison and mismatches | Execution, Sources, Mapping |
| Audit | Append-only event record | |
| Platform control | Tenant/account directory and restricted job metadata; provider registry/route policy revisions, rollout and redacted audit | Access metadata and explicitly contracted job/AI status projections only |

Two rules are enforced by architecture tests:

1. **Intelligence cannot reference Execution or any target write contract.** The intended capability boundary excludes every target write path; prove this with known-bad architecture fixtures and real composition/tool-registry tests. A shared assembly's internal visibility is not a compiler-enforced module boundary.
2. **Execution cannot reference Intelligence.** Migrations run with AI switched off.

Mapping and Review ask for AI help through an interface that Intelligence implements. The rule-only implementation is the default. Intelligence queries only read contracts for current eligible memory/evidence and cannot create a human decision. Cache, examples and precedent are untrusted candidate inputs, checked by current deterministic validation and human review. Context construction and attempt budgets belong to Intelligence; tenant quota may be delegated to Tollgate but Coaequo's local job/window caps never are. [Context design](context-engineering.md) details the module-local contracts; no extra service or database.

## Proposed solution layout

```text
src/
  Coaequo.Api/              HTTP, auth, MCP endpoint, streaming
  Coaequo.Worker/           background processing
  Coaequo.Modules/          one folder and namespace per module
  Coaequo.TargetSimulator/  NovaLearn with fault injection
  Coaequo.DataGenerator/    seeded synthetic data
tests/
  Coaequo.UnitTests/
  Coaequo.IntegrationTests/ Testcontainers and failure injection
  Coaequo.ArchitectureTests/
  browser/                     Playwright
evals/
  datasets/                portable golden cases, expected outcomes and rule manifests
  Coaequo.Evals/            optional .NET runner integration when execution is approved
web/                           Angular workbench, served by the API
```

Projects are created when a slice needs them. A module becomes its own project only when namespace rules prove too weak.

## Technology choices

| Concern | Choice | Reason |
| --- | --- | --- |
| Runtime | .NET 10 | LTS, supported to November 2028 |
| Model access | Microsoft.Extensions.AI | Provider-neutral `IChatClient` with middleware for tools, caching, and telemetry |
| Agent | Microsoft Agent Framework | Generally available since April 2026; Microsoft's stated successor to Semantic Kernel for agents |
| Tool interoperability | Official MCP C# SDK | Stable, maintained, hosts in ASP.NET Core |
| Module state | Npgsql / Dapper + explicit SQL | Scoped transactions, version CAS, immutable evidence and locks; EF Core migration registry (ADR0049) |
| Bulk paths, claims, retrieval | Npgsql and Dapper | `COPY`, `SKIP LOCKED`, and hybrid search need explicit SQL |
| Messaging | RabbitMQ with CAP | Built-in PostgreSQL outbox |
| Evaluation | Portable dataset/check rules; optional Microsoft.Extensions.AI.Evaluation + .NET adapter | Exact domain metrics independent of language; existing C# application integration and optional calibrated subjective judge |
| Embeddings | ONNX Runtime in our own process | No key, no cost for each call, no Python service |
| Sign-in | OpenID Connect, session on the server | Roles work at once, and no token is in the browser |
| Workbench | Angular 22, English and Vietnamese | Shares tools and tests with the Tollgate console |

The alternatives and trade-offs of each choice are in the [ADRs](adr/README.md).

## Work distribution

PostgreSQL holds the truth about work; RabbitMQ only says that work may be available. A worker that receives a signal claims rows from the database. A periodic sweep finds work whose signal was lost. Losing, duplicating, or reordering a message therefore affects latency, not correctness.

Broker interruption degrades notification rather than DB-owned work. A metadata-only discovery projection and new tenant-scoped non-owner transaction separate cross-tenant scheduling hints from content/claims. Durable quotas and fair bounded scheduling protect control-plane capacity. Per-role health, admission/backpressure, restore quarantine and measured release gates: [production safety contract](production-safety-contract.md) and [operations](operations.md).

## Main flow

```mermaid
sequenceDiagram
    actor E as Engineer
    actor A as Approver
    participant API
    participant DB as PostgreSQL
    participant W as Worker
    participant T as Target
    E->>API: Upload CSV
    API->>DB: Snapshot (importing) + signal
    W->>DB: Stream rows, profile, seal snapshot
    E->>API: Review and publish mapping
    E->>API: Create and validate plan
    API->>DB: Plan, batches, items, content hash
    A->>API: Approve hash
    E->>API: Start
    loop Each batch
        W->>DB: Claim with lease
        W->>DB: Recheck approval, versions, policy
        W->>DB: Record attempts
        W->>T: Conditional write + idempotency key
        W->>DB: Record outcomes
    end
    W->>T: Read back
    W->>DB: Reconciliation result
```

## Observability

One trace connects request, job, batch, investigation, context manifest/reservation attempt, cache/memory eligibility, and target write/read-back. Database correlation and attempt IDs survive restart. AI spans follow pinned supported OpenTelemetry generative-AI conventions, without raw prompts, records or secrets. Restricted IDs belong in audit/traces/logs, never metric labels. Bound labels by module/purpose/outcome/route/connector/locale, not tenant/job/record/version hashes. [Operations](operations.md) defines SLI guardrails, fault runbooks, offline CI, staged synthetic shadow/canary, kill switches and tested rollback; implementation stays slice by slice.

Target identity arbitration prevents independently approved plans from bypassing an unresolved effect; connector and approval pin the destination namespace and outbound digest. Keep a narrow AI read facade, no generic service locator or writer registry. See [ADR 0040](adr/0040-target-effect-arbitration.md) and [ADR 0043](adr/0043-module-boundary-proof.md).
