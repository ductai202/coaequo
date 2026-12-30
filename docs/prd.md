# Product requirements

Status: Proposed

## Problem

Moving data between enterprise learning platforms fails in predictable ways. Schemas do not line up, the same person exists under several identifiers, business rules live in documents nobody has read recently, and a job that dies halfway leaves nobody sure what was written. Teams handle this with spreadsheets and one-off scripts, which leave little evidence of why a record ended up the way it did.

## Product

Coaequo is a workbench that takes a dataset from source to target and keeps proof of every decision on the way. AI reduces the manual work of mapping fields and investigating ambiguous records. Deterministic code decides what is valid, who may approve it, and what is written.

The project is also a working demonstration that a complete AI integration, from retrieval to agents to evaluation, can be built in C#/.NET without a Python service.

## Users

| Role | Needs to |
| --- | --- |
| Data engineer | Connect sources, profile data, build mappings, run migrations |
| Data steward | Resolve conflicts, judge AI proposals, own the business rules |
| Approver | See impact and evidence, then approve or reject |
| Operator | Watch runs, pause, resume, and handle dead letters |
| Auditor | Trace any target value back to its source, rule, and approver |
| Tenant administrator | Own tenant members, settings, allowed AI route/model and budget |
| Platform super admin | Cross-tenant account/tenant/job metadata, lifecycle and AI-provider policy control; no default content access, approval or write authority |

One person may hold several roles, but cannot approve their own request where separation of duties applies.

## Goals

| # | Goal | How it is judged |
| --- | --- | --- |
| G1 | No silent data loss or duplication | Failure-injection tests end with a reconciliation that accounts for every planned record |
| G2 | AI measurably reduces review work | Compared with the rule-only baseline on a fixed test set ([evaluation](evaluation.md)) |
| G3 | AI cannot cause an unauthorized or invalid write | Adversarial cases and boundary tests; the model has no write path |
| G4 | Every written value is explainable | Audit trail links target field, source field, mapping version, and approval |
| G5 | Work survives process, broker, and provider failure | Each failure in [migration execution](migration-execution.md) has a passing test |
| G6 | The whole backend and AI stack runs on .NET | No Python service in application/ingestion/AI orchestration; portable evaluation cases/check rules independent of language, optional Coaequo runner C# |

Numeric targets are set after the first baseline measurement, not guessed here.

## Functional requirements

| ID | Requirement |
| --- | --- |
| F1 | Import CSV/Excel, read PostgreSQL, and read a REST API through one connector contract |
| F2 | Discover schema, sample data, and report nulls, duplicates, candidate keys, and type problems |
| F3 | Store each import as an immutable, versioned snapshot |
| F4 | Propose mappings with rules first, and use AI only for fields the rules leave ambiguous |
| F5 | Express transformations only in an allowlisted DSL |
| F6 | Answer policy questions from versioned documents, with citations the server has verified |
| F7 | Investigate conflicts with a bounded agent that has read-only tools |
| F8 | Validate mappings, records, references, versions, and permissions before any write |
| F9 | Require approval for risky work, bound to the exact content approved |
| F10 | Execute in resumable batches with pause, cancel, retry, and dead-letter handling |
| F11 | Reconcile after execution and support retry of selected records |
| F12 | Record audit events for every decision and state change |
| F13 | Let the user reject any AI suggestion and continue without AI |
| F14 | Run the sample scenario without an AI key, with recorded answers that are marked as such |
| F15 | Optionally route model calls through Tollgate AI, with a key and budget for each tenant |
| F16 | Offer a friendly, accessible, fully localized English and Vietnamese workbench with adaptive layouts and evidence/checks before decisions |
| F17 | Deterministic context builder enforces request window/output, persisted job limits and route-aware tenant spend; preserve identity/evidence, abstain on insufficient context |
| F18 | Authorized human-reviewed mapping/resolution precedent as scoped/versioned candidate only; stale/revoked excluded, no auto-accept |
| F19 | Optional exact candidate cache and evidence-seed semantic cache measured against baseline, never similarity approval/final mapping/merge |
| F20 | Curated synthetic portable evaluation data/checking rules, few-shot dev-only manifest, release and operational safeguards |
| F21 | Separate metadata-only platform console for account, tenant, job and aggregate health/status with explicit scope, filtered views, audited lifecycle and safe pause actions |
| F22 | Versioned platform provider/model/credential-reference registry, gated policy revisions, tenant allowlist/caps, explicit direct/Tollgate/replay, scoped canary/rollback and pinned in-flight AI jobs |

## Quality requirements

- **Memory:** imports and migrations stream; memory use does not grow with dataset size.
- **Degradation:** with the AI provider down, everything except AI suggestions still works.
- **Isolation:** every tenant query, tool, retrieval, precedent, context artifact and cache entry is scoped to tenant and current authorized case/audience, schema and policy versions; exact scope key is not permission. Platform super admin accesses restricted metadata only, no wildcard RLS bypass, raw data or impersonation. Tenant admin acts inside tenant allowlist. See [platform administration](platform-administration.md).
- **Provider independence:** changing the model provider is a configuration change plus an evaluation run.
- **Telemetry:** record content/prompts/credentials are not logged by default, trace IDs restricted and metric labels bounded.
- **Safety and recovery:** uncertain external write with lost response cannot be blindly replayed; reconcile against plan and report unproven outcomes, no early completion. Context/attempt usage uncertainty is held and visible, not counted as free.
- **Review usability:** low cognitive load, progressive disclosure, clear blocked vs nonblocking exception and explicit human mapping decision distinct from migration approval, keyboard/focus and EN/VI state parity across desktop/responsive; no uncalibrated model estimate presented as a probability.
- **Release:** offline deterministic PR replay with no keys; separate authorized fixed held-out live evaluation and safety gate; staged synthetic trial, kill switch, rollback, dependency/secret scans/SBOM. See [operations](operations.md).

## Non-goals

- A general document chatbot, personal assistant memory or unbounded autonomous agent.
- A general ETL product or a visual pipeline designer.
- Migrating course content files such as SCORM packages or video.
- Training or fine-tuning models.
- Real-time synchronization before the core workflow is proven.
- A public website. It is planned later as separate work.
- Claims of exactly-once execution across independent systems.
- Real customer data or claims of real enterprise use.
