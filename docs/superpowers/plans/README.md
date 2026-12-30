# Phase 1.5 — Implementation plan portfolio

**Status: Phase 1.5 planning baseline approved for publication by the owner (2026-12-30). NOT RUN.** Phase 1.4 finished with owner approval of all 21 screen designs. This portfolio specifies all ten vertical slices, not application implementation. Only S01 may proceed after explicit owner execution authorization and required proposed decision approvals. S02–S09 each require prior slice evidence/review and explicit go-ahead; S10 is optional and independently gated. Publication of this documentation is separately authorized; no dependency installation, code, builds or live AI spend is authorized by the planning decision. Plans may be revised based on earlier evidence; later slice names/interfaces are proposed contracts, not irreversible implementation choices.

Read [shared plan contract](00-plan-contract.md) before each slice. Source of scope is the approved [design overview](../../superpowers/specs/2026-12-27-coaequo-design.md), [roadmap](../../roadmap.md), [PRD](../../prd.md), [architecture](../../architecture.md), [business rules](../../business-rules.md), [domain model](../../domain-model.md), [workflows](../../workflows.md), [migration execution](../../migration-execution.md), [AI design](../../ai-design.md), [retrieval](../../rag-design.md), [context engineering](../../context-engineering.md), [evaluation](../../evaluation.md), [threat model](../../threat-model.md), [operations](../../operations.md), [platform administration](../../platform-administration.md) and [ADRs](../../adr/README.md). Use local developer guidance without publishing it. Keep synthetic-only, C#/.NET10 backend and AI, modular monolith API+worker, PostgreSQL durable work and pgvector, CAP/RabbitMQ signals, Angular workbench EN/VI, no unnecessary services/Redis, optional Tollgate never required. AI proposes; deterministic checks and human approval control execution.

## Plan index and release/dependency gates

| Slice / detailed plan | Prerequisite | Deliverable / next handoff | Acceptance authority |
| --- | --- | --- | --- |
| [01 — Durable learner migration](01-durable-learner-migration.md) | Approved S01 plan, scaffold and ADR refinements | CSV→sealed+profile→rule mapping→validated approved plan→safe worker+target simulator→reconcile/trace; tenant/RLS/platform metadata, local Compose/CI, portable baseline cases | P1–P15/P48/P49/P51–P55; 100k synthetic measured end-to-end; no blind replay or invalid approval |
| [02 — Courses, enrollments, conflicts](02-courses-enrollments-conflicts.md) | S01 accepted | Two CSV sources, identity links/ownership, manual conflict decisions, parent dependency and policy reapproval, relation reconciliation, typed read/evidence boundary | P16/P17/P49 plus S01 regression, held parents and new child plans |
| [03 — AI mapping and provider control](03-ai-mapping-provider-control.md) | S01–S02 accepted and AI ADR/cost/eval gates | Provider-neutral pipeline with context/reservation/structured candidates, direct/replay registry/pinned jobs, exact candidate cache/few-shot only gated, portable evaluator, rule-only baseline | P18–P21/P35–38/P42/P44–46/P50–52/P56–58/P60; no live call without separate approval |
| [04 — Policy retrieval and precedents](04-policy-retrieval-precedents.md) | S03 admitted contracts and S04 trial decisions | Scoped policy ingestion/versions, local ONNX embeddings/reranker/advanced RAG, verified citations, reviewed precedent reader; optional semantic candidate seed OFF if unsafe/unmeasured | P22–25/P39–41/P43, R0–R6/H0–H1/S0–S1 metrics, safe abstention |
| [05 — Conflict investigator](05-conflict-investigator.md) | S04 current evidence/citations, S03 limits | Bounded read-only tool registry, agent, durable checkpoint, stream and current human proposal | P25–27/P37–41/P47/P51, original budget, no partial/unauthorized output |
| [06 — MCP and reconciliation explanation](06-mcp-reconciliation-explanation.md) | S05 read-only tool and S01/02 deterministic readback | Scoped MCP tools and read-only explanations, objective checks + optional calibrated subjective judge, bounded critic experiment | Tool parity, tenant/case scope and no writes/false findings; compare I2/I3, no automatic enable |
| [07 — Tollgate integration](07-tollgate-integration.md) | S03/S05/S06 pinned pipeline and verified gateway contract | Optional gateway adapter, tenant binding/delegated spend/key, local job limits and uncertainty, trace/stream; explicit no direct fallback | P31–34/P38/P45–47/P58–60, two test tenants, core independent |
| [08 — Source connectors, progress and certificates](08-source-connectors-progress-certificates.md) | S01/02 source/target contracts and prior accepted slices | Excel/Postgres/REST sources, checkpoint or restart proof, progress/certificate rules, ordered writes and reconciliation | P28/P29 plus earlier P/BR regressions, no false sealed snapshot; typed capability limits |
| [09 — Operational hardening](09-operational-hardening.md) | S01–08 accepted, safe rollout/CI gates and owner limits | Docker/Helm, pod kill, recovery runbooks, redacted metrics/dashboard, gated canary/rollback, benchmark/demo reports, no real customer claims | P30/P50–52/P55/P56/P60 and regression including P6–9/P48/P49, actual measurements only |
| [10 — Optional incremental sync](10-optional-incremental-sync.md) | S09 proven core plus separate owner GO and feed contract/capability evidence | Small supported incremental snapshot/plan path, existing approval+recovery, deliberate feature-off if unsupported | P28/P29, P6–9/P48/P49 and auth/retention; no full CDC platform, no destructive deletion, no guarantee without proof |

Owner approved architecture review corrections (design only). [Safety contract](../../production-safety-contract.md), ADR 0040-0043: P61-P66 and P68 are mandatory S01 gates; extend in S02/S03/S08/S10 as applicable. S09 includes measured fair-admission benchmark and S09-T09 backup/PITR restore quarantine before real pilot. Earlier accepted ADRs and 21-screen baseline remain. Proposed [ADR 0044](../../adr/0044-vectigal-control-ownership.md) adds P69/P70/T42/T43 and mode-aware controls without altering historical ADR0026: Direct Coaequo-owned upstream config/budget/retry/cache, Vectigal (formerly Tollgate AI; `tollgate` literal retained) sole owner of gateway upstream providers/keys/region/retention/spend/resilience/fallback/accounting. Coaequo controls local binding/alias/limits/application safety, no gateway admin or dual writer, pins local revision not upstream policy; observed request/snapshot/identity or unknown, pause on unproven drift.

## Coverage matrix - invariants and owners

IDs link to actual [failure catalogue](../../migration-execution.md#failure-catalogue) and [threat model](../../threat-model.md#threats). Each ID is a planned observed automated test/invariant, not a status code or passed checkbox. Keep explicit acceptance artifact and fault fixture per ID when implementation is authorized. Regress all earlier scoped safety cases when a boundary changes; S09 verifies combined matrix. Tests may cover multiple IDs; record actual matching assertion and environment. Primary owners listed, extensions/regression mandatory where specified.

| Failure IDs | Slice primary/extension | Evidence expected |
| --- | --- | --- |
| P1, P2 | 01 (T05/T06/T08), 02, 08 | Duplicate/conflict row accounting; checkpoint resume exact rows, immutable source and seal checks |
| P3, P4, P5 | 01 (T04/T10), 09 | Redelivered signal, one DB claim, crash before write recovers; no duplicate effect |
| P6, P7, P8, P9, P48 | 01 (T10/T11), 02/08/09/10 regression | Lost response, old zombie after last lease check, proven same-key idempotent or strict absence+no late dispatch/commit proof; otherwise Unknown, no blind replay, report late duplicate |
| P10, P11 | 01 (T10), 09 | Broker down and DB unavailable before intent, durable sweep and no unauthorized call |
| P12, P13, P14, P15 | 01 (T02/T09/T10), 02/08 regression | Independent exact hash/expired/stale/revoked approval, cancel and preserve in-flight/unknown, cross-tenant refusal+audit |
| P16, P17 | 02 (T04–T07), 08/09 regression | Mid-run policy change pause + fresh remaining approval, parent failure blocks children and safe new child plan |
| P18, P19, P20, P21 | 03 (T03/T07–T10/T12), 07 extensions | bounded retry/repair/fallback to rules, no budget oversubscription, provider/model switch gate |
| P22, P23, P24 | 04 | verified citation and active policy only, deletion cannot be resurrected |
| P25, P26, P27 | 04/05, 06 | injection isolation, hard limits and inconclusive, durable original-budget resume |
| P28, P29 | 08, 10 optional | connector rate/backoff/checkpoint and changed source no false seal |
| P30 | 09 | pod termination in active migration, restart safely and report actual outcomes |
| P31, P32, P33, P34 | 07 (P34 also 05) | tenant gateway quota isolated, unknown no auto repeat, revoked/down no direct, incomplete stream not proposal |
| P35, P36, P37, P38 | 03 (T05–T08/T12), 05/07 | recording missing typed unavailable, mandatory context fits window or abstain, atomic job/tenant reserve, remote overrun/unknown real cost held and pause |
| P39, P40, P41 | 04/05 | preserve identity/constraints/evidence on compaction/rewrite; scoped precedents no stale or foreign reuse/authority |
| P42, P43, P44 | 03(T11/T12)/04 | exact model/scope/version cache invalidation, dangerous semantic near-miss rejection, dev example split leakage block |
| P45, P46, P47 | 03/05/07 | served identity and token cap drift gate, bounded jitter/surge, incomplete stream/step never approved; unknown bill retained |
| P49 | 01 (T12)/02(T07)/08/09 | same counts wrong identity/value/ref/duplicate caught; no silent correction |
| P50, P51, P52 | 01/03/05/09 | scoped rollout/kill safety, no secrets/PII/IDs in telemetry labels, dependency+SBOM+deterministic release gates |
| P53, P54, P55 | 01 (T02/T03/T10), 09 | distinct platform role, no raw/impersonation/self-grant/domain write, scope revoke and park preserve Unknown |
| P56, P57, P58, P59, P60 | 03/07/09 | gate/CAS/revision pins, credential refs and no readback, scoped allowlist/caps/cache, no Tollgate bypass, scoped canary rollback preserves identity/usage |
| P61, P62, P63 | 01 (T08/T10/T11), 02, 08, 09, optional 10 | Independent-plan durable target identity ownership, actual sends/effects through late commit, exact key/digest and scoped target namespace |
| P64, P65 | 01 (T02/T10), 09 (T01/T02) | Broker-degraded PG readiness/sweep, pooled scope/no global bypass |
| P66 | 01 (T10 baseline), 09 (T07) | Tenant/target fair admission and worker/pool/queue capacity, B progress and measured drain with 1/2/4 workers |
| P67 | 09 (T09) | Backup/PITR, object verification, post-anchor external effect and current revocation/unknown usage, independently reviewed quarantine release |
| P68 | 01 (T01), 03 (T01), 09 regression | Known-bad static dependency fixture, real DI/tool closure and AI-off core |
| P69 | 03 (T02/T14), 07 (T08), 09 regression | Mode-specific single control owner; direct standalone, gateway binding/alias only, no upstream writer/dual budget/retry/cache, no hidden direct fallback |
| P70 | 07 (T08), 09 regression | Local pin only, trustworthy observed gateway policy/request/served identity or unknown; incompatible drift pause/abstain, usage and historical evidence preserved |

| Threat IDs | Primary slice(s) | Planned proof |
| --- | --- | --- |
| T1, T2, T3 | 03/04/05 | untrusted inputs, read-only capability, typed citations and reviewer-visible evidence before decision |
| T4, T5, T6, T7 | 03/04/05/06 | scoped SQL/tool/case auth and masking; plain text/no remote content; no write path |
| T8, T9, T10, T11 | 01/03/07/08 | allowlisted connector/provider egress, credential refs/redaction, bounded parsing/formulas, allowlisted DSL |
| T12, T13, T15, T19 | 01/02 | exact independent approval + current roles and versions, append-only audit, CSRF/session |
| T14, T18 | 03/05/07 | atomic budget and bounded execution, recorded synthetic distinct and missing refused |
| T16 | 07 | tenant gateway key bound server-side, two tenants |
| T17 | 04 | pinned licensed embedding artifact/hash and reject changed file |
| T20, T21 | 03/04/05/07 | anchor-preserving deterministic context and job/window/cumulative cost with unknown retained |
| T22, T23, T24, T25 | 03/04/05 | scoped precedent/revocation, version cache, optional semantic safe miss, dev/held-out split |
| T26 | 01/02/08/09/10 | unknown remote dispatch proof/old worker race, full reconciliation |
| T27, T28 | 03/05/07/09, 01 baseline | incomplete or changed provider never applied; version/licence/security/secret/SBOM and redaction |
| T29, T30, T31 | 01/03/09 | metadata-only platform distinct grant; no cross-tenant content/approval/unsafe retry |
| T32, T33, T34, T35 | 03/07/09 | allowlisted endpoint + secret refs, gated immutable policy CAS, gateway binding/caps no hidden bypass, scoped rollback |
| T36, T37 | 01/02/08/09 | Owner/digest proof and verified destination namespace/alias |
| T38, T39 | 01/09 | Scoped discovery/pool RLS and fair degraded admission |
| T40 | 09 | Restore quarantine and no stale grants/duplicate remote writes |
| T41 | 01/03/09 | Actual read-only composition and architecture gates |
| T42 | 03/07/09 | Single-owner route-mode API/UI and tenant binding/alias, no external admin or monetary dual writer |
| T43 | 07/09 | Observed policy/capability/model drift gating and trustworthy attribution/Unknown retention |

| Requirements and rules | Primary slices and explicit outcome |
| --- | --- |
| F1–F3 | 01/02 CSV and profiles, 08 all connector types with sealed snapshot proof, optional 10 |
| F4–F5 | 01/02 deterministic mapping/DSL, 03 model candidate, 04 evidence, no code from model |
| F6–F7 | 04 retrieval/citation, 05 bounded tools, 06 read-only MCP; no model write |
| F8–F12 | 01/02 plan validation, approval/version/cancel/unknown, execution/relationship reconciliation/audit; further connector/ops checks 08–10 |
| F13–F15 | 03 AI switch off and replay, 07 optional delegated Tollgate; core independent |
| F16 | Every slice actual EN/VI UI states, visible check/warnings before human decision, accessibility, browser responsive; no false compliance |
| F17 | 03 deterministic context/budget, 05 cumulative investigations, 07 delegated tenant spend, 09 kill/monitor |
| F18 | 04 reviewed scoped precedent, 05 current authorization; not autonomous memory |
| F19 | 03 exact candidate response cache, 04 optional semantic IDs only experiment, OFF unless evidence |
| F20 | 01 portable baseline case/rule schema, 03/04/05/06/07/08 measured objective eval and approved live budgets, 09 gated release |
| F21 | 01 platform metadata-only, 09 fleet monitoring/incident handoff; no global raw content |
| F22 | 03 direct/replay registry, 07 gateway delegation, 09 scoped rollout/rollback, pins+secret refs+no hidden fallback |
| BR01–BR04 | 01/02 identity, duplicate/merge held; 08 additional connector/entity versions |
| BR05–BR06 | 01/02 typed DSL null/empty, explicit high-risk clear |
| BR07–BR08 | 02 dependency graph, 08 progress/certificate reference validation |
| BR09–BR10 | 01/02 immutable source/current version, 08/10 consistent input |
| BR11–BR13 | 01/02 retention and no missing→deletion, 08/10 explicit supported deactivation, no hard delete |
| BR14–BR18 | 01/02 partial/unknown and independent exact hash approval; apply unchanged in every later slice |

### ADR ownership and unresolved decision gates

All records 0001-0044 in [ADR index](../../adr/README.md). Accepted/provisional stay historical, proposed remain proposed. S01: 0001, 0002, 0003, 0004, 0005, 0006, 0007, 0008, 0009, 0010, 0011, 0012, 0013, 0014, 0028, 0035, 0036, 0037, 0038. S02 extends 0005, 0007, 0008, 0011, 0036/0038 across entity/approval rules. S03: 0015, 0016, 0017, 0018, 0027, 0032, 0034, 0035, 0037, 0039, 0044. S04: 0019, 0020, 0021, 0031, 0033, 0034. S05: 0022, 0023, 0032, 0033. S06: 0024, 0025, 0027/0035. S07: 0026, 0032, 0037, 0039, 0044. S08 reuses 0005–0009/0011/0036. S09: 0028, 0029, 0030, 0037, 0038, 0039, 0044. S10 optional new scope/capability decision (not predetermined beyond core invariants).

Before respective slice, obtain explicit owner approval or record rejected/refined proposal: S01 actual SDK/pinned packages and storage/target capability trial, 0035 portable cases, 0036 strict unknown safety, 0037 CI gates, 0038 privileged lifecycle; S02 allowed merge/deactivation and policy rules/thresholds; S03 provider/model/secret store and allowlist, context tokenizer and purpose window, job/tenant caps and route ownership, 0032/0034/0035/0037/0039, eval held-out budget; S04 local artifact licence/model/calibration and R0–R6/optional candidate benchmark 0021/0031/0033/0034; S05 cumulative limits/retention, original attempt recovery; S06 optional judge calibration and critic experiment; S07 pin verified gateway contract and test bindings/limits/cost; S08 connector consistency/retention proof; S09 cluster/alert thresholds/rollback and canary stop condition from observed baseline; S10 explicit GO only after supported cursor/delete/order proof. If evidence inconclusive, keep optional features OFF/rule-only, no invented gain. Change materially different assumptions with new approved ADR, do not rewrite historical decisions.

### Screen coverage (21 approved design baseline)

| # | Screen | Planned slice(s) |
| --- | --- | --- |
| 1 | Sign in | 01 |
| 2 | Overview | 01, update each slice |
| 3 | Connections | 01, 02, 08, optional 10 |
| 4 | Datasets/import | 01, 02, 08, optional 10 |
| 5 | Dataset profile | 01, 02, 08 |
| 6 | Mapping | 01, 02, 03, 04 |
| 7 | Plan/checks | 01, 02, 08, optional 10 |
| 8 | Approval queue | 01, 02, 08, optional 10 |
| 9 | Approval request | 01, 02, 08, optional 10 |
| 10 | Run progress | 01, 02, 08, 09, optional 10 |
| 11 | Reconciliation | 01, 02, 06, 08, optional 10 |
| 12 | Value trace/audit | 01, 02, 06, 08 |
| 13 | Members/roles | 01 |
| 14 | Conflict queue | 02, 05 |
| 15 | Conflict investigation | 02 manual, 05 bounded live/replay, 06 read-only explanation where authorized |
| 16 | Policy documents and search | 04 |
| 17 | Tenant AI settings, usage/cost | 03, 07 |
| 18 | Evaluation | 03–07 and 09 report, NOT RUN until evaluated |
| 19 | Operations | 09 |
| 20 | Platform Console | 01 metadata baseline, 09 fleet/health |
| 21 | Platform AI Provider Control | 03 direct/replay and mode ownership, 07 Vectigal observed alias/binding/status, 09 rollout/ops |

Each implemented screen gets functional Angular+Playwright checks, current authorization server-side, bilingual state and keyboard/focus/responsive verification, no fabricated evidence/claims. Preserve draft/filters across locale, warning/contradiction visible before action, no raw platform content, no blind replay. Private mockups remain local; this plan contains no private paths/data or copied prototype artifacts.

## Approval and reporting

Owner approved the ten-plan portfolio for publication as the planning baseline on 2026-12-30.

- [ ] Confirm explicit S01 execution authorization and material ADR/decision gates before first code. Review each later plan against actual predecessor output and test evidence; revise with explicit ADR/gate before executing.
- [ ] Independent reviewer checks each slice's TDD RED/GREEN/REFACTOR evidence, fault injection and security tests, coverage, API/schema contracts, actual UI and documentation. Approved synthetic demo and measured test artifact recorded; no fabricated metrics, no hidden live call. Never trade data integrity/authorization against performance score.
- [ ] Every implementation task uses the approved execution workflow (subagent-driven development when authorized, or inline plan execution by choice); keep work scoped and code review before handoff. Actual commits/pushes only with applicable user authorization, no publication of local mockups or private instructions.
- [ ] Begin S01 only after explicit execution authorization and applicable decision gates. Phase 1.5 planning/approved publication is complete; this document records implementation-ready plans, not implemented functionality or verification. No code has been written as part of this planning task.
