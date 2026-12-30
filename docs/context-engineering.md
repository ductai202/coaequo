# Context engineering for AI-assisted migration

Status: Proposed. Design only; no implementation or measurement exists yet.

Every call must be sufficiently grounded, small enough, and reproducible. Coaequo is not a chatbot and needs no personal conversation memory. These features support mapping, retrieval and investigations without weakening execution or the rule-only path. All backend and AI orchestration remain C#/.NET, PostgreSQL and local ONNX where useful. See [AI design](ai-design.md), [retrieval](rag-design.md), [evaluation](evaluation.md), and [domain model](domain-model.md).

## 1. Deterministic context builder (slice 3; extended in 4 and 5)

One Intelligence builder takes immutable purpose, server-derived authorization, current schema/snapshot and policy versions, prompt/output/tool schema versions, candidate/evidence references. Every caller (including rewrite, repair, explanation and agent steps) uses it. Model cannot choose scope or enlarge budget. Retrieved text and tool outputs are data, not instructions. Execution has no dependency on builder.

| Input class | Packing |
| --- | --- |
| System policy, task, output schema, permitted tools | Mandatory, versioned, never dropped |
| Case/field, IDs, schema metadata, masked samples, exact constraints | Mandatory identity and ambiguity anchors; preserve codes, dates, units, types, ownership and versions |
| Current policy and contradictions | Rank by relevance/provenance; preserve exact reference, version/hash/location and necessary verbatim excerpt; never quietly drop a binding constraint or contradiction |
| Tool results | Typed bounded rows/fields/bytes/tokens; include count, truncation flag and authorized artifact ID; scoped follow-up for detail |
| Domain memory and few-shot examples | Optional, marked candidate precedent/example, not current evidence or rules |
| Historical step state | Deterministic summary from verified observations, contradiction and evidence references; not arbitrary conversation or model reasoning |

Pack mandatory envelope, current case facts/constraints, required policy/evidence, then optional items. Stable ranking and ID tie-break; version algorithm. Redact/validate before counting. Never truncate JSON, identifiers, or a quote away from its qualifier. If mandatory facts or required evidence cannot fit, split an independent mapping batch, narrow the request, or abstain with `context_limit`. Fail to manual review, not guess.

### Different budget boundaries

| Limit | Owner | Enforcement |
| --- | --- | --- |
| Model request/window | Coaequo on every route | Pin capability and use lower of configured and supported window; count serialized messages, tool/output schema, adapter overhead; reserve output/reasoning allowance |
| Investigation/mapping job | Coaequo on every route | Persist cumulative attempt tokens, maximum calls, retries and active wall-clock; count rewrite, repair, fallback and unknown/repeated calls across restart |
| Tenant spend/concurrency | Coaequo direct; Tollgate for its route | Reserve worst-case allowed attempt before direct dispatch against tenant and job; no hidden direct fallback for gateway tenant |
| Replay | Coaequo | No provider/network spend; verify window, scopes, usage fixtures and job limits |

Compute maximum input as min(usable model window, configured request window) minus reserved output and counting safety margin. Clamp total by remaining job budget; request provider output cap. The existing 40,000-token investigation limit is cumulative, not one context window. Set per-purpose output reserve, actual model/context configuration, and threshold before implementation trials, no assumed provider window. Count final serialized request with provider/model compatible tokenizer in C# when available. Otherwise use pinned conservative estimator, lower cap and measured margin against reported usage. Calibrate EN/VI, tables, JSON and code; character count is not tokens. Revalidate model/route and limits on fallback or drift. Resolve the versioned platform-allowed route/model at new job admission; pin it and original limits through resume. Current revocation, kill switch and provider capability still gate each attempt; changed eligible model/config requires a new separately authorized job or an explicit compatible pre-evaluated direct fallback, not hidden substitution. See [platform control](platform-administration.md). Unknown capability: conservative verified cap, otherwise abstain.

Atomic reservation on every live route: conditional job transaction checks aggregate token/attempt limits. Direct route additionally locks tenant ledger then job in fixed order; both consumed + outstanding + new upper bound must fit. Tollgate route reserves local investigation/job attempt capacity before gateway dispatch but does not create its own competing tenant currency quota. Record attempt and reservation before dispatch; commit, call outside transaction. Settle actual usage once by attempt ID, count output/reasoning/cached input prices if reported, retries reserve separately. Lease expiry is not proof of no billing. Unknown usage stays reserved or conservative charge (`usage_unknown`), later reconcile with authorized provider/gateway ledger; no automatic release or fake zero. If reported usage exceeds reserve, count real overrun, pause affected new calls and adjust cap. Local estimates cannot guarantee external price/billing. Gateway owns tenant currency quota, Coaequo job cap always applies. Partial stream is incomplete. Outcome-unknown call never repeats automatically; retry/fallback only with known safe route, deadline and new reservation.

```mermaid
sequenceDiagram
    participant W as Mapping or investigator
    participant C as Context builder
    participant R as Scoped reads
    participant L as Reservation ledger
    participant P as Model route
    W->>C: Purpose, versions, references
    C->>R: Reauthorize and read bounded facts
    R-->>C: Evidence IDs and content
    C->>C: Pack, count, reserve output
    alt Cannot fit mandatory input
        C-->>W: Abstain or split independent batch
    else Fits
        C->>L: Reserve attempt atomically
        L-->>C: Reservation ID or limit reason
        C->>P: Call within cap, no open transaction
        P-->>C: Complete response or failure and usage
        C->>L: Settle or retain unknown reservation
        C->>R: Revalidate references and versions
        C-->>W: Valid proposal or abstain
    end
```

### Reservation state and checkpoint contracts

Proposed attempt states: `Reserved` (capacity held before dispatch), `Dispatched` (provider call may have occurred), `Settled` (observed usage persisted once), `Unknown` (response or usage unresolved, reservation/conservative charge held), `CancelledBeforeDispatch` (provably no provider call, release). Conditional transition to `Dispatched` before I/O, settle by attempt ID from Dispatched/Unknown, idempotent repeated settlement returns same record; never transition Dispatched to cancelled based solely on timeout. Job usage includes every attempt and outstanding maximum. No network call inside budget transaction. Reservation uses tenant/month and job versions; actual cost overrun cannot be predicted exactly, but blocks new dispatch when cap exceeded. A local replay uses fixture usage instead of creating paid reservations.

### Checkpoints and compact context

Persist versioned checkpoint, step sequence/lease epoch, original job limits and costs, pending attempt IDs, selected evidence refs, observations and next work. Commit completed validated read/response step and event together. Deterministic compact summary is projection of verified observations: record/field ID, type, source/target version, result code, evidence/artifact ID, contradictions, remaining uncertainty. No hidden chain of thought or free-form generated summary replacing evidence. Optional model compression/rewrite must preserve keyed anchors: identity, numeric/date value, negation, scope, version, source and reference; otherwise revert to original or abstain. Keep protected artifact resolvable under scope/retention; no unrestricted transcript archive. If evidence is deleted/expired or unauthorized, reject stale checkpoint conclusion; no resurrection through summaries. Starting tool rows cap 20, also bound columns, bytes and tokens; return counts and truncation. Stream steps provisional, complete parsed verified response only becomes proposal. Resume uses original budgets and reconciles outstanding attempts; repeated reads may be safe but possibly billed calls are not blindly repeated.

Retrieval rewrite preserves exact IDs/codes, negatives, schema/policy and filters; server supplies authorization and scope separately, never accepts model filters as authority. Reject altered anchors; one corrective rewrite maximum. Follow-up read via server-issued artifact ID rechecks scope, charges attempt budget and returns bounded result. Context telemetry records builder/prompt/schema versions, scope/input hash, count method, estimated/actual token counts, window/output reserve, admitted/omitted counts by class, truncation/abstention reason and attempt status. Evidence IDs link to authorized review/audit, not metric labels or record text.

## 2. Versioned domain memory (slice 4 candidates; slice 5 investigations)

Memory is structured human-approved precedent referencing an accepted mapping version or steward-resolved conflict, decision/approval, reusable rationale, exact constraints and evidence. It is NOT personal memory, raw conversation, model self-written conclusions, or standing authorization for new cases. Never learn automatically from clicks, drafts, unreviewed proposals or hidden held-out cases. Rule-only matching stays the same; memory optionally ranks/shows candidate prior decisions. New cases still need current deterministic validation, human review and separate migration approval.

Server scope: tenant, effective allowed audience/classification, source and target connection/entity and schema hashes (not names), DSL version, active policy/document revision/hash, decision/resolution and evidence provenance. Store reference and sanitized reusable subset, not new raw personal facts. Only authorized reviewer promotes a verified accepted mapping or known resolution; separate audited idempotent action keyed by decision and scope hash. New immutable version on change. Match exact compatible scope; changed schema needs explicit review and replacement, never similarity auto-accept.

```mermaid
stateDiagram-v2
    [*] --> Active: Authorized promotion with verified decision
    Active --> Stale: Dependency or freshness changed
    Active --> Revoked: Authorized revocation
    Active --> Superseded: Approved replacement
    Stale --> Superseded: Re-review creates replacement
    Stale --> Revoked
    Revoked --> [*]
    Superseded --> [*]
```

Read under current tenant/record authorization and PostgreSQL RLS. Revalidate dependency epochs, decision/approval/evidence status and hashes, reviewer eligibility, freshness/expiry before admission/display/acceptance. Schema/policy change, deleted/revoked evidence/approval, access change or expiry makes old entry ineligible immediately; DB eligibility/tombstone and epoch changes are authoritative, cleanup is not a security boundary. Store lineage without deleted raw content. Failed memory read = no candidate, mapping can continue manually. No execution reference to memory.

Proposed API surface (Review/Mapping): `POST /memory/entries` with decision ref, scope and expected version; server validates and binds scope. `POST /memory/entries/{id}/revoke` with expected version/reason. `GET /memory/entries` authorized reviewer only. Intelligence consumes read-only exact-scope candidate lookup and provenance; no model or MCP write tool. Report eligible/rejected/stale/revoked counts.

## 3. Cache scope, not authority (slice 3 exact; slice 4 experiment)

**Exact response cache, direct only:** store bounded validated-format candidate responses or retrieval rewrites only under content/retention policy, no raw personal record facts. Never cache approval, final mapping/merge decision, validation authorization or target write/outcomes. Skip sensitive requests, tool continuations, partial/unknown/error results. PostgreSQL; no Redis initially. Hit is still untrusted candidate: current authorization, schema, policy, citation and deterministic validation + review gates run again. No provider call or new paid token usage on true hit. Tollgate route keeps Coaequo response cache off; replay distinct and labelled.

Canonical key: tenant + effective access/case/actor scope fingerprint and permission epoch + purpose + route/provider/resolved model/route-config revision/active scope epoch + prompt, few-shot manifest, output/tool schema and context-builder versions/hashes + source/target connection/entity/schema/snapshot/content hash + policy/document/retrieval/memory revision + locale/config/sampling + canonical masked input and admitted evidence/artifact hashes. Deterministic serialization + hash; matching hash is **not** permission. Filter by tenant/ACL in query and reauthorize before use. Configured TTL upper bound, not substitute for dependency/version/deletion/ACL check. Changes invalidate via current namespace/dependency epoch transaction immediately; cleanup asynchronous, stale in-flight workers cannot repopulate new namespace. Cache unavailable = miss under normal budget, not fail-open; bounded concurrency avoids stampede. Audit hit and reason without raw content.

**Semantic candidate cache experiment, default OFF:** not an answer cache. Only passage IDs for low-risk policy retrieval may seed the next retrieval. Match exact tenant/authorized audience, source/target connection/entity/schema, policy/dependency epoch, purpose, language, embedding/version, search config, and exact identity/field/code/number/date/negation/current-vs-historical intent anchors before comparing similarity. Store only safe normalized query/embedding representation and candidate IDs with short configured TTL; no raw data. Never reuse proposal, final mapping/merge, approval, decision, write, or old reranked final answer. Always re-fetch active passages under current ACL, run current exact/keyword checks, rerank against actual query, check evidence sufficiency/contradictions/citations. Fall back to fresh full hybrid search on anchors/epoch/ACL mismatch, insufficient support or uncertainty. Cached IDs are candidates, not proof. If fresh full search still needed, count no saved work. No cache hit bypasses RAG filters or deterministic gate.

Calibrate similarity cutoff/TTL on development, freeze before held-out. Benchmark fresh vs seeded retrieval for hit/miss, false hits (same-ish query but changed code, negation, tenant/schema/policy), necessary evidence recall, downstream correctness, p95 latency, invalidation/storage and compute. Agree noninferiority/performance targets before test. Cross-scope hit, stale citation, dangerous false hit = hard fail. Keep OFF if measurable benefit absent, recall/correctness worse or stale/invalidations frequent; optional experiment not release dependency. PostgreSQL/pgvector first; add no Redis or semantic store before measurement.

## 4. Curated few-shot examples (slice 3; ablate)

Versioned human-reviewed synthetic examples illustrate structured output, abstention, malformed/unsafe cases, evidence usage; never contain current tenant data or holdout inputs/answers. Manifest: ID, purpose, schema/output version, source family, dev-only split, label/rule provenance, reviewer, data hash. Label example separately in prompt as illustrative, not current fact/action or policy. Static small sets by purpose/format; admitted only after mandatory context fits. No auto-learning from acceptance, self-generated model output, or prior unresolved cases.

Compare same prompt with and without few-shot (and optional example counts) on fixed development cases, freeze prompt, then held-out. Check exact/near-duplicate and scenario-family overlap against protected holdout; leakage => quarantine report/examples, replace affected set/version before a new evaluation. No tuning on held-out. Use deterministic checks for objective outcomes; calibrated judge only genuinely subjective explanation quality. Keep simpler baseline if no measurable gain or budget cost outside agreed limits.

## Invariants

- Model output, memory, cache, examples cannot mutate target data, grant access, close conflict, publish mapping or approve/execute plan.
- Current authorization, schema and policy are authoritative. Unknown/stale = miss, abstain or manual review, never silently guess.
- Same validated inputs and versioned config yield same context selection/key; required facts and conflicts explainable by provenance; no duplicate/over-budget attempt silently dispatched.
- Every paid or uncertain attempt accounted. Remote price and actual usage can be uncertain/overrun; disclose rather than claim guaranteed exact billing.
- No raw personal data in logs/cache/example sets. Feature switches independent of durable-core rule-only path.
- Benchmark incremental improvements against existing advanced RAG, rule-only baselines; no invented scores.

See [0032](adr/0032-context-budget.md), [0033](adr/0033-domain-memory.md), [0034](adr/0034-scoped-cache.md), [0035](adr/0035-portable-evaluation.md), [failure catalogue](migration-execution.md#failure-catalogue), [operations](operations.md) and [evaluation experiments](evaluation.md#context-memory-cache-and-example-experiments).
