# Coaequo design overview

- Status: Architecture approved provisionally by the developer on 2026-12-27. Advanced retrieval, portable evaluation, context engineering, production-operation and platform administration/provider-control extensions and safety/ownership refinements (ADRs 0032-0044) remain proposed. On 2026-12-30 the owner approved the full 21-screen design family, including platform console and provider control, closing Phase 1.4. V3's guided evidence-ledger direction is the common baseline. Phase 1.5 planning completed on 2026-12-30 with owner approval to publish the [ten-slice plan portfolio](../plans/README.md) as the implementation planning baseline; obtain explicit Slice 1 execution authorization and relevant decision approvals before implementation. This design approval does not approve application implementation or change the status of proposed ADRs.
- Date: 2026-12-27

This page is the entry point. It says what is built and why, and which document has the details. All 21 screen designs have been chosen; the owner-approved Phase 1.5 [implementation planning baseline](../plans/README.md) specifies all ten slices, without claiming any implementation or acceptance evidence.

## Intent

Coaequo moves learning data from old systems to a new one, and keeps proof of each decision. It shows that a complete AI integration can be built in C#, without a Python service, and that it keeps working when something fails.

There is no deadline. Depth and evidence are more important than speed.

## Goals

1. Data is not lost or duplicated without notice, even if a worker dies.
2. AI reduces manual work, measured against rules without AI.
3. AI cannot write, approve, or start anything.
4. Each AI technique has a measurable job: structured output, deterministic context/window and cumulative limits, tools/agent, advanced retrieval/local embeddings, scoped human-reviewed precedents, optional candidate cache, curated few-shot, portable evaluation, streaming, guardrails, cost control, MCP and optional gateway. No personal/self-written memory or similarity final decision cache.
5. Production problems have a proposed test: 70 failures in the [catalogue](../../migration-execution.md#failure-catalogue), including lost external write response, uncertain cost, context overflow, stale scope and evaluation leakage. No results yet.

**It would be a failure if** the result were a chatbot with a database, if AI quality were claimed without measurement, or if it only worked together with Tollgate.

Things that are not built are listed in the [requirements](../../prd.md#non-goals).

## Approaches

**Order of work**

| Approach | Gain | Loss |
| --- | --- | --- |
| **Durable core first, then AI (chosen)** | Baseline for AI, and an early proof of recovery | AI is visible later |
| AI first | AI is visible early | Nothing proves that data is written correctly |
| Layer by layer | Each layer is finished once | The first complete run comes late |

**Shape of the system**

| Approach | Gain | Loss |
| --- | --- | --- |
| **Modular monolith, API and worker (chosen)** | Local transactions, separate scaling, simple to run | Both are released together |
| Microservices | Independent releases | Distributed transactions without a need |
| Workflow engine such as Temporal | Durability is ready-made | Hides what the project should show |

## Decided by the developer

- C# for the whole backend and all AI, without Python.
- Durable core first.
- Embeddings run inside the C# process.
- Vectigal (formerly Tollgate AI; compatible `tollgate` identifier) is optional, with scoped application key/allowed alias per tenant, delegated gateway monetary budget, clear errors and authorized request trace. Coaequo owns direct upstream settings and app safety; Vectigal exclusively owns its upstream provider config/keys/region/retention/billing/resilience. No remote admin writer or assumed remote revision pin; see [ADR 0044](../../adr/0044-vectigal-control-ownership.md).
- The project runs locally with Docker. A public website comes later.
- Every decision has an ADR with trade-offs.
- The developer approves all screens before implementation. Drawings stay in the project folder.
- Implementation follows test-driven development. Browser tests use Playwright.

## Proposed in this design

| Proposal | Reason |
| --- | --- |
| Angular instead of React | Shares tools, sign-in, and tests with the Tollgate console |
| English and Vietnamese | As in the Tollgate console |
| Prompts stay in this repository | Coaequo works alone |
| AI results are never accepted automatically | One wrong mapping changes thousands of records |
| OpenAI and Anthropic, one small model each at first | Both were already tested with Tollgate |
| Recorded AI answers for the demonstration | Anyone can try it without a key |
| No Redis at first | No measured need |

The 44 decision records (0001–0031 prior baseline, 0032–0044 new proposals) are in the [ADRs](../../adr/README.md). They preserve original choices; 0035 and 0036 refine earlier provisional records without rewriting history.

## Where the details are

| Question | Document |
| --- | --- |
| What must it do? | [Requirements](../../prd.md), [business rules](../../business-rules.md) |
| How is it built? | [Architecture](../../architecture.md), [data model](../../domain-model.md) |
| How does each process run? | [Workflows](../../workflows.md), [migration execution](../../migration-execution.md) |
| What does AI do, and what can it not do? | [AI design](../../ai-design.md), [context engineering](../../context-engineering.md), [threat model](../../threat-model.md) |
| How are policies found? | [Retrieval design](../../rag-design.md) |
| How is AI measured? | [Evaluation](../../evaluation.md) |
| How are operational risks and release gates handled? | [Operations](../../operations.md) |
| Who controls platform tenants, accounts, jobs and provider policies? | [Platform administration](../../platform-administration.md) |
| In which order? | [Roadmap](../../roadmap.md) |

## Screens

| # | Screen | For | Slice |
| --- | --- | --- | --- |
| 1 | Sign in | Everyone | 1 |
| 2 | Overview: what needs attention | Everyone | 1 |
| 3 | Connections | Engineer | 1 |
| 4 | Datasets and import progress | Engineer | 1 |
| 5 | Dataset profile | Engineer | 1 |
| 6 | Mapping, with AI proposals and evidence | Engineer | 1, 3, 4 |
| 7 | Plan and its checks | Engineer | 1 |
| 8 | Approval queue | Approver | 1 |
| 9 | Approval request | Approver | 1 |
| 10 | Run progress | Operator | 1 |
| 11 | Reconciliation | Operator | 1 |
| 12 | Trace of a value, and audit history | Auditor | 1 |
| 13 | Members and roles | Tenant administrator | 1 |
| 14 | Conflict queue | Steward | 2 |
| 15 | Conflict investigation, live | Steward | 2, 5 |
| 16 | Policy documents and search test | Steward | 4 |
| 17 | AI settings, usage, and cost | Tenant administrator | 3, 7 |
| 18 | Evaluation results | Engineer | 3 |
| 19 | Operations | Operator | 9 |
| 20 | Platform Console: account, tenant and job metadata, scoped lifecycle/incident controls and audit | Platform super admin | 1, 9 |
| 21 | Platform AI Provider Control: registry, credentials refs, allowed tenant routes, revision gates and rollout | Platform super admin | 3, 7, 9 |

Drawings also cover important states: nothing there yet, no permission, AI unavailable, budget used up, approval no longer valid, paused run, and recorded answer.

Each screen that shows AI output separates three things: what the model says, what the system checked, and what a person decided.

### Friendly workbench design direction (all 21 screens approved, Phase 1.4)

A guided evidence-ledger candidate was prototyped locally for field mapping only. It prioritizes the review queue, clear before/after preview, concise evidence and warnings before a record/reject/defer decision, collapsed passed checks with expandable details, and separate queue/detail views on narrow screens. EN/VI switch preserves draft state. The synthetic prototypes are design artifacts, not implemented product screens or verified migrations. On 2026-12-30 the owner approved all 21 screens, including screens 20-21, using the V3 mapping style and guided review flow as the baseline; Phase 1.4 is complete. The approval covers this design family, not application implementation, final accessibility conformance, security proof, evaluation results or acceptance of proposed ADRs 0032-0044. Keep local design artifacts out of published documentation. Apply consistent layout, labels, tokens, interactions and feedback in implementation; Slice 1 requires explicit execution authorization and relevant decision approval before app code.

- **Low cognitive load:** clear one task and next safe action; searchable/sortable/filterable dense ledger for large data, guided review, plain human copy, progressive disclosure of technical details. Warnings/contradictions and causal evidence visible before decisions; collapse only passed checks, never hide blockers. Explicit `AI suggested` / `Verified` / `Human decision`, distinct mapping decision vs plan approval; model estimate is an opinion, never fake calibrated probability/automatic permission. Show current versioned citation, stale/no evidence, affected vs held counts, illustrative sample vs measured scope, why disabled and safe next action.
- **Responsive + accessible:** desktop list/detail, mobile/tablet separate queue/detail or single-column, return focus and preserve draft. Test 1440/1024/768/390/320 widths and 200% zoom, avoid horizontal page overflow; keyboard focus/visible indicator, semantic table/header/progress, labelled controls, contrast and touch target, live announcements, neutral heading after decision/undo (not next Accept). Evidence/checks before action across all widths. Test actual Angular UI with Playwright when implemented, plus manual accessibility review; mockups do not establish compliance.
- **Full EN/VI localization:** actual labels, errors, empty/loading/permission/offline/AI unavailable/budget/held/stale/revoked/partial-run/recorded states, accessible names/live status, dates/numbers; preserve technical identifiers/citations and meaning. Local font/glyph coverage and long-label checks. Toggle must preserve filters, selection, draft and decisions. Explicit synthetic/replay/no-write display. No fake confidence or evidence.
- **Platform console/provider control:** clearly label platform scope distinct from tenant scope, metadata-only list/detail and bounded search; no raw learner/prompt or secret access, no impersonation. Show exact tenant/job/purpose affected, current vs proposed revision and impact, verified/unknown health, gate NOT RUN unless measured, staged rollout and rollback consequences, reason and confirmation before lifecycle/change, write-only credential rotation, explicit route/delegated budget, pinned in-flight jobs, deny unauthorized action and preserve audit/version. Local prototype synthetic; no credentials or live connection. Screen 17 remains tenant settings under platform allowance. Screen 21 is mode-aware: Direct upstream provider/model, quota/retry/fallback/cache controls only Direct; Vectigal local binding/alias/application-key ref and job/agent caps only, gateway upstream controls disabled/hidden with reason, observed status/usage/policy version and trustworthy resolved model read-only or unknown, authorized Vectigal console link. Replay independent. Pin local revision; unproven gateway drift pauses/abstains. See [platform administration](../../platform-administration.md).
- **Operator/auditor:** unknown writes, uncertain costs and validation state get plain reason and safe next step. No UI that blindly resends an unknown target write or bypasses independent approval. Authorized evidence/approval/version history stays traceable.

## Left to the implementer

Class and file structure inside a module, exact table columns, sizes of batches, times for leases and retries, and texts of messages. Numbers are starting values and are tuned by measurement.

Trials at the start of slices 4 and 5 may change the embedding model, reranking, and the use of Agent Framework. The ADRs say how each trial is decided.
