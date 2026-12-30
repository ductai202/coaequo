# AI design

Status: Proposed

## Who decides what

| Step | Deterministic code | AI | Person |
| --- | --- | --- | --- |
| Profiling | Computes all statistics | | |
| Mapping | Exact, normalized, alias, and type matching | Ranks candidates for fields still ambiguous | Accepts or rejects |
| Transformation | Validates and executes the DSL | Suggests an operation and parameters | Accepts or rejects |
| Policy lookup | Filters by access and version, verifies citations | Reads and summarizes | |
| Conflict | Detects, and limits the investigation | Gathers evidence, proposes a resolution | Decides |
| Validation, approval checks, execution | All of it | | Approves |
| Reconciliation | Computes every mismatch | Explains and prioritizes | Resolves |

## AI capabilities and why each is here

Each capability has a job in the workflow. If it does not beat the simpler option in evaluation, it is removed and the result is written down.

| Capability | Job in Coaequo | Slice |
| --- | --- | --- |
| Structured output | Mapping proposals as typed, validated objects | 3 |
| Provider abstraction | Same code against OpenAI, Anthropic, and recorded answers | 3 |
| Prompt versioning | Every proposal records the prompt that produced it | 3 |
| Resilience and fallback | Timeouts, 429 handling, circuit breaker, second model, then rule-only | 3 |
| Cost control | Per-request window, persisted job/tenant budgets, attempt reservation and exact candidate response cache | 3 |
| Context engineering | Versioned deterministic packing, required anchors, bounded tool outputs and structured context summaries | 3, 5 |
| Curated examples | Versioned dev-only few-shot examples, optional after ablation | 3 |
| Domain memory | Reviewed prior decisions as versioned scoped candidate evidence, not approval | 4, 5 |
| Semantic candidate cache | Optional low-risk retrieval seed; enabled only after benchmark and safety checks | 4 |
| Offline evaluation | Golden dataset, regression gate in CI | 3 |
| Local embeddings | An ONNX model inside .NET, for search in English and Vietnamese | 4 |
| RAG | Mapping policies and system documentation | 4 |
| Advanced retrieval | Context in passages, small to large, question building, one corrective step | 4 |
| Hybrid search | Codes such as `st_cd` need keywords; paraphrases need vectors | 4 |
| Reranking | A local cross-encoder in .NET sorts the results of the search | 4 |
| Verified citations | Evidence a reviewer can open | 4 |
| Tool calling | Investigator reads records and policies | 5 |
| Bounded agent | Multi-step conflict investigation | 5 |
| Human in the loop | Agent output becomes a proposal awaiting a person | 5 |
| Streaming | Live investigation steps in the workbench | 5 |
| Durable agent state | Resume an investigation after a worker restart | 5 |
| Guardrails | Injection, PII, and output checks | 3 to 5 |
| MCP server | The same read-only tools for external AI clients | 6 |
| GenAI observability | Tokens, cost, latency, tool failures | 3 onward |
| Exception explanation | Summarizes and prioritizes reconciliation mismatches | 6 |
| AI gateway | Keys, budgets, cost, and one trace for each customer, through Tollgate | 7 |
| LLM-as-judge | Scores explanation quality only, checked against human labels | 6 |
| Multi-agent | Experiment: a critic agent against the single agent | 6 |

Left out: fine-tuning, a chat interface, and generic personal or self-written long-term agent memory. Reviewed scoped domain precedents are a separate optional capability; they are not standing authorization. Design details and failure boundaries: [context engineering](context-engineering.md).

## Calling a model

Calls go through one `IChatClient` pipeline on every route. Each tenant/purpose uses one explicitly allowed [route](workflows.md#calling-ai-three-routes): direct, Tollgate, or replay. New jobs resolve the active immutable **local** route revision (direct model/provider config, Vectigal binding/application key ref and allowed alias/verified capability contract, or replay). A resumed job retains local pins and original job limits, subject to current authorization, credential eligibility and kill switch, not a pinned upstream Vectigal deployment/policy. See proposed [ADR 0044](adr/0044-vectigal-control-ownership.md). Vectigal is the gateway formerly called Tollgate AI (`tollgate` remains compatible). Direct provider controls belong to Coaequo; gateway upstream deployment/key/region/retention/monetary budget, resilience/fallback and authoritative accounting belong only to Vectigal. No shared DB, global admin key, remote router mutation, duplicated tenant quota or cache. Coaequo retains app-specific context, RAG/ONNX, prompts/evaluation/precedent and safety in every mode. Tenant admin chooses within platform allowlist; platform changes are validated, evaluated, scoped and audited. Existing business approvals and deterministic migrations are independent of a provider change. See [provider control](platform-administration.md). Authorization, deterministic context builder, per-request window/output reserve, persisted job limits and telemetry surround route dispatch. Direct route: tenant budget guard, exact candidate response cache, resilience and atomic attempt reservation before actual provider dispatch. A cache hit incurs no new provider charge; current validation and authorization still run.

- The exact cache key includes tenant and authorized audience/case scope and ACL epoch, provider/resolved model, route/config revision and active scope epoch, canonical input/evidence, source/target schema/snapshot, policy version, locale/config, prompt/tool/output/example/context-builder versions. TTL alone never authorizes reuse. Candidate responses only, not final decisions/approval/writes; no Coaequo response cache on gateway route.
- Direct route single retry layer (no provider SDK retries) for known retryable failure, 429/5xx or known-not-dispatched timeout within one deadline, `Retry-After`, jitter and bounded attempts. Distinguish ambiguous outcomes after dispatch: no automatic repeat, even when tools only read. Partial response is not a proposal. A fallback needs an explicitly pre-approved compatible model/adapter for this direct route, its own funded attempt and model window check; never bypass Tollgate tenant quota or silently switch from replay. Credential/model/route revocation blocks new dispatch and unsafe result admission; keep unresolved usage. On gateway route Vectigal handles upstream resilience; Coaequo may make a bounded new funded request only on explicitly safe contract-authorized 429 with Retry-After and no x-should-retry:false, never hidden 5xx/unknown retry. Admission and each step verify authorized alias and capability contract, record observed gateway request ID/policy revision and trustworthy served identity/ledger when available (otherwise unknown), do not claim upstream revision pin. Incompatible or unproven multi-step drift pauses/abstains pending revalidation.
- Before each real dispatch atomically reserve worst-case allowed tokens/currency against job and direct tenant consumed plus outstanding limits, settle actual usage once. Uncertain usage remains reserved or conservatively charged until evidence resolves it; actual provider overrun is an incident, not claimed impossible. All routes enforce request and job limits, not just monthly quota.
- Invalid structured output gets at most one repair attempt with validation errors, subject to current budget/window/authorization. Afterwards manual review.
- When evidence/context cannot fit, limit is reached, or AI unavailable, abstain with typed reason (`context_limit`, `ai_budget_exhausted`, `ai_outcome_unknown`, `ai_unavailable`). The rule-only/manual workflow continues.

See [context engineering](context-engineering.md#1-deterministic-context-builder-slice-3-extended-in-4-and-5) and [production operations](operations.md).

## Mapping proposals

Rules run first. Only fields without a single confident rule match reach the model, scoped independent fields per call and never one call per record. The deterministic builder preserves exact schema and current policy anchors and can split the batch rather than truncate required facts. Optional scoped precedents and reviewed dev-only examples are labelled separately, never accepted as authority.

A proposal contains the source field, target field, transformation, evidence references, constraints, risk, model, prompt version, and the model's own confidence. The model may also abstain.

Before a person sees a proposal, code checks that both field IDs exist in the current schemas, the transformation is valid DSL, the types are compatible, sampled rows transform without error, and every evidence reference resolves. Failed proposals are stored as invalid and counted.

The interface labels confidence as "model estimate". It is not shown as a probability, and it does not trigger automatic acceptance.

## Knowledge and retrieval

Pipeline: upload, extract text, split by heading with location, embed with the [local model](adr/0019-local-embeddings.md), activate.

- **Retrieval:** an [advanced pipeline](rag-design.md) with a switch for each step. PostgreSQL full-text and pgvector results are combined with reciprocal rank fusion, and sorted by a local reranker. Tenant, access scope, and active version are filtered inside both queries, not afterwards.
- **Citations:** the model may cite only chunk IDs given to it in that request. The server checks each ID and quotes the stored text itself. An unknown ID invalidates the proposal.
- **Superseded policies:** excluded by default. A historical question must ask for them and gets them labelled.
- **Deletion:** a deleted document is hidden immediately, then its chunks and embeddings are removed. Ingestion jobs recheck the document's state in the same transaction that writes chunks, so a late job cannot bring it back.
- **Lineage:** proposals record chunk IDs and content hashes. When a document changes or is deleted, dependent open proposals are flagged.

## Conflict investigator

One agent, read-only tools, hard limits. It ends with a proposed resolution, evidence, contradictions, remaining uncertainty, next action, and risk, or it abstains.

| Limit | Starting value |
| --- | --- |
| Tool calls | 12 |
| Duration | 90 seconds of active work |
| Tokens | 40,000 |
| Retries per tool call | 1 |
| Rows per tool result | 20, plus purpose-specific field/byte/token limit |

Limits are enforced by code outside the model loop, and are tuned with evaluation data. Reaching one ends the investigation as `inconclusive` with the evidence so far.

State is saved after each validated step, with original limits, lease, pending attempt IDs, compact structured observations/contradictions and authorized evidence/artifact references. Repeating a read-only tool is safe for data, but a model call interrupted after dispatch may still be billed; resolve outstanding attempt state and budget before retry, never reset limits. Partial streams and stale/unauthorized evidence cannot become proposals.

### Tools

| Tool | Returns | Scope |
| --- | --- | --- |
| `GetSourceRecord` | One source record, sensitive fields masked | Records linked to the case |
| `GetTargetRecord` | One target record, masked | Records linked to the case |
| `FindCandidateMatches` | Ranked candidates with matching reasons | Same tenant and entity |
| `CompareFieldValues` | Equal, different, or missing per field | Records linked to the case |
| `GetRecordHistory` | Versions and change times | Records linked to the case |
| `GetRelatedEnrollments` | Enrollments with status and dates | Learners linked to the case |
| `GetSchemaDefinition` | Fields and types | Datasets in the case |
| `GetMappingPolicy` | Policy chunks with IDs | Active, accessible documents |

"Linked to the case" includes candidates that an earlier `FindCandidateMatches` call returned.

Every tool:

- takes the tenant, user, and case from server context, never from model arguments;
- validates arguments and returns a structured error for bad ones;
- has a 5-second timeout and row/field/byte/token limits; returns typed data, total/truncated count where known and authorized artifact ID for scoped follow-up rather than unbounded output;
- writes an audit event and a trace span without record content;
- runs with a database role that has no write permission on business data.

`CompareFieldValues` works on real values on the server and returns only the comparison. The model can learn that two masked emails are equal without seeing them.

### MCP

The MCP server exposes the same tool implementations with the same authorization, over authenticated HTTP. It offers no write, approve, or execute tool. An external client selects a case it may access, and the server binds the scope to it.
