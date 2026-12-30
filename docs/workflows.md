# Workflows

Status: Proposed

Each workflow names its trigger, steps, result, and what happens when something goes wrong. Execution and reconciliation are described in [migration execution](migration-execution.md).

```mermaid
flowchart LR
    A["A. Import<br/>and profile"] --> B["B. Map fields"]
    K["K. Policy<br/>documents"] --> B
    K --> C["C. Investigate<br/>conflicts"]
    B --> D["D. Validate<br/>plan"]
    C --> D
    D --> E["E. Approve"]
    E --> F["F. Migrate"]
    F --> G["G. Reconcile"]
    G -->|retry selected records| D
```

## A. Import and profile

**Trigger:** an engineer uploads a file or starts a read from a connection.

```mermaid
stateDiagram-v2
    [*] --> Receiving
    Receiving --> Importing: file complete, hash stored
    Importing --> Importing: resumed after a crash
    Importing --> Profiling: all rows read
    Profiling --> Sealed: totals agree
    Receiving --> Failed: broken or too large
    Importing --> Failed: format or limit error
    Importing --> Cancelled: cancelled
    Sealed --> [*]
    Failed --> [*]
    Cancelled --> [*]
```

1. The API streams the file to object storage, and computes its hash on the way. It never holds the whole file in memory.
2. The worker detects the encoding, delimiter, and header. If it is not sure, the engineer confirms.
3. Rows are written in groups with `COPY`. Each group and the resume position are saved in one transaction.
4. A row that cannot be parsed goes to `rejected_row` with a reason. It does not stop the import.
5. Profiling counts nulls, empty values, placeholders, distinct values, formats, and possible keys.
6. The snapshot is sealed if rows read = accepted + rejected. A sealed snapshot never changes.

| Problem | Behaviour |
| --- | --- |
| Worker dies | Another one continues from the saved position |
| Same file again | Recognized by its hash. The person can open the old snapshot or import it again |
| Too many rejected rows | Import finishes, but the snapshot needs confirmation before it is used |
| Source changes while it is read | See slice 8: the snapshot is not marked as consistent |

## B. Map fields

**Trigger:** an engineer creates a mapping from a sealed snapshot to a target entity.

```mermaid
sequenceDiagram
    actor E as Engineer
    participant M as Mapping
    participant I as Intelligence
    participant K as Knowledge
    participant L as Model
    E->>M: Create mapping
    M->>M: Match by name, alias, type, rule
    M->>I: Only fields that stay ambiguous
    I->>K: Current scoped policy and reviewed precedents (slice 4)
    K-->>I: Passages and candidate precedent IDs
    I->>I: Deterministic context pack, gate window and job budget
    I->>L: Bounded fields, masked samples, required evidence
    L-->>I: Complete proposal or abstain
    I->>I: Check fields, types, transformation, citations
    I-->>M: Valid proposals
    M-->>E: Rule matches, proposals, open fields
    E->>M: Accept, change, or reject each one
    E->>M: Publish version
```

- Proposals arrive in the background. The engineer can work by hand meanwhile.
- If the engineer maps a field first, a proposal that arrives later does not replace it.
- A scoped prior mapping/resolution or cache hit is labelled as a candidate; current policy/evidence and schema validation still run. Reviewer records a mapping decision, not a migration approval. A separately authorized promotion can create a reusable domain precedent after verified decision, with provenance and scope; no self-written memory.
- Publishing needs every required target field mapped or explicitly left out, and no undecided proposal.
- A published version never changes. An edit creates the next version.

## C. Investigate conflicts

**Trigger:** a rule finds a case it may not decide, such as two learners with one email. From slice 5, a steward can start an AI investigation.

```mermaid
stateDiagram-v2
    [*] --> Open
    Open --> Investigating: steward starts it
    Investigating --> Proposed: conclusion passed the checks
    Investigating --> Open: inconclusive, limit, or AI unavailable
    Proposed --> Open: rejected
    Proposed --> Resolved: accepted
    Open --> Resolved: decided by hand
    Resolved --> [*]
```

1. A worker claims investigation with lease and loads original limits, outstanding attempts, structured checkpoint and evidence/artifact references. Reauthorize current case and dependencies; no stale resume.
2. Context builder packs bounded input and reserves output using model limit; before a model attempt atomically checks cumulative calls/time/tokens plus applicable direct tenant quota. If not enough, end inconclusive with evidence so far.
3. A tool checks tenant, case and arguments, reads, masks, returns at most 20 rows plus bounded fields/bytes/tokens; truncated results have typed counts/authorized artifact ID for scoped follow-up. Scope from server, never model arguments.
4. Step and validated observations/checkpoint/cost are persisted by stable sequence; stream in-progress display, never use partial response as conclusion. Interrupted possibly billed attempt retains reservation/unknown cost, not blind repeat. Compact structured summary preserves exact identifiers, constraints, contradiction and reference IDs.
5. Conclusion names evidence. Server checks each ref was admitted/read, active, authorized/version-matched, and still resolves to stored evidence. Optional reviewed precedent remains only supporting candidate; no self-written memory.
6. Steward accepts or rejects. High-risk resolution such as merge also goes into separate plan approval; no AI/cache/memory can resolve or write without current deterministic checks and human decision.

If source or target data changed since the investigation, the proposal is marked as outdated and cannot be accepted.

## K. Policy documents

**Trigger:** a steward uploads a document or a new version.

1. Text is extracted from Markdown, text, Word, or PDF. A scanned PDF without text is refused with an explanation.
2. The text is split by heading, to fit the embedding model, and each part keeps its location.
3. The local model computes vectors.
4. The steward activates the version. In one transaction it becomes active, and the previous one becomes superseded.
5. Deleting hides the document at once. A job then removes text and vectors.

A job checks in its last transaction that the document still exists and version is still wanted. A slow job cannot bring deleted text back. Activation, supersession, deletion and access changes advance current dependency/authorization namespace atomically; memory, cache and existing proposal references revalidate current eligibility. Old cached candidates never revive content or replace policy. Cleanup removes protected text/embeddings and retains allowed tombstone lineage.

## D. Validate a plan

**Trigger:** an engineer creates a plan from a snapshot and a mapping version.

Checks run in this order, and all results are shown together:

1. Mapping version is published, and fits the schema of the snapshot.
2. The person may use both systems.
3. Each record: transformation, required values, types, and code tables.
4. References to parents, in this plan or already migrated.
5. Lookup in the target: create, update, unchanged, or conflict, by the [ownership rules](business-rules.md#who-owns-which-field).
6. Open conflict cases are held back and listed.
7. Items, batches, idempotency keys, and the content hash are stored.

A record that fails is excluded and listed. It does not block the others. The plan shows both numbers, and so does the approval request.

The plan preview must bind validated target connection/identity contract and exact deterministic outbound payload digests to the scope hash. A target change invalidates approval; ambiguous alias or conflicting identity is Held.

## E. Approve

**Trigger:** an engineer requests approval of a validated plan.

```mermaid
sequenceDiagram
    actor R as Requester
    actor A as Approver
    participant V as Review
    participant X as Execution
    R->>V: Request approval of a content hash
    V-->>A: Impact, risky items, evidence, checks
    A->>V: Approve or reject, with a reason
    V->>V: Role? Not the requester? Not expired? Same hash?
    V-->>R: Decision
    R->>X: Start
    X->>V: Still valid?
    loop Before each batch
        X->>V: Still valid?
    end
```

If two approvers decide at the same time, the database accepts the first. The second person sees who decided, and how.

## Calling AI: three routes

Each tenant/purpose has one effective route under a versioned platform allowlist and tenant selection. The rest of the application calls the same interface; each new job resolves a pinned local route revision/direct model or Vectigal binding+allowed alias/compatible contract, or replay fixture, and each attempt checks current eligibility, kill state, capability and budget. A resumed job uses the original local revision/limits while eligible, not a pinned upstream gateway policy/deployment. Vectigal (formerly Tollgate AI; `tollgate` literal retained) owns upstream configuration and provider resilience/billing. Verify alias/capability at each admission/step; record observed request and policy revision plus trustworthy served/ledger identity or unknown, pause/abstain for unexpected incompatible or unproven drift. No silent model switch or hidden direct fallback. See [ADR 0044](adr/0044-vectigal-control-ownership.md). [Platform administration](platform-administration.md) covers registry, route proposal, scoped rollout and rollback.

```mermaid
flowchart TD
    call["Mapping, investigator,<br/>explanation"] --> pre["Authorization, masked data,<br/>context window and job cap"]
    pre --> route{"Route of<br/>the tenant"}
    route -->|direct| own["Direct budget guard,<br/>exact candidate cache,<br/>funded attempts"]
    own --> prov["OpenAI or Anthropic"]
    route -->|tollgate| tg["Same local job cap,<br/>tenant key,<br/>no direct fallback"]
    tg --> gate["Tollgate AI"]
    gate --> prov
    route -->|replay| rec["Recorded answer"]
    prov --> post["Schema and citation checks"]
    rec --> post
    post --> prop["Proposal for a person"]
```

| Topic | Direct | Tollgate | Replay |
| --- | --- | --- | --- |
| Budget for a tenant | Coaequo | Tollgate | None needed |
| Retry | Known retryable 429/5xx/known-not-dispatched timeout, bounded by funded attempt and deadline; outcome unknown after dispatch is held | Only a 429 with `retry-after`, unless `x-should-retry` is `false`; no repeat on unknown | None |
| Fallback to another provider | Only an explicitly evaluated compatible direct fallback in pinned policy, funded separately | Vectigal under verified compatible gateway contract (no upstream pin); never direct | None |
| Cost shown | Actual usage and pinned price table when known; uncertain reserve flagged | Gateway ledger by request ID if available; unknown remains visible | "Recorded answer" |
| Embeddings | Local | Local | Local |

Model context window/output reserve and cumulative investigation/job limits always belong to Coaequo on every route. Tenant billed quota, upstream provider/deployment keys, region/retention and provider resilience/fallback/accounting on gateway route belong solely to Vectigal (Tollgate); Coaequo does not write its control plane or issue keys, retains local job/agent limits, app context/RAG/ONNX, prompts/golden rules/evaluation, precedents and safety. No shared DB, dual writer or admin key. No Coaequo exact response cache on Tollgate. Partial, truncated or outcome-unknown response never promoted; retain budget evidence and reconcile separately before any authorized new attempt. See [context engineering](context-engineering.md).

**Errors from Tollgate** are translated once, at the border:

| From Tollgate | In Coaequo | The person sees |
| --- | --- | --- |
| 429 `budget_exceeded` | `ai_budget_exhausted` | This month's AI budget is used up. You can continue by hand |
| 429 `rate_limited`, `concurrency_limited`, `token_rate_limited` | Wait, then try again within the deadline | AI is busy and continues soon |
| 401, 403 | `ai_not_configured`, and operators are told | AI access of this customer needs attention |
| 400 `no_capable_deployment` | `ai_not_configured` | The same, and the log names the missing capability |
| 502 `provider_outcome_unknown`, 504 | `ai_outcome_unknown`, no automatic repeat; preserve unknown usage and reconcile first | The answer was lost and may have cost money. Review the attempt or continue by hand |
| 503, or no connection | `ai_unavailable` | AI is not available. You can continue by hand |
| Stream without `[DONE]` | Incomplete, never used as an answer | The answer was cut off. Try again? |

## Replay for the demonstration

- A recording belongs to a purpose, a sample case, a step, and a prompt version. This key does not depend on small differences in vector results between processors.
- Recordings come from real calls with synthetic data. They store the model and date, and the interface shows both.
- Schema, scope, and citation checks still run on a recorded answer.
- Tools and database reads are real. Only the answer of the model is recorded.
- CI uses stricter prompt/example/context-builder/output schema/input and dependency version keys: changed recording contract fails rather than calling live API. Offline deterministic replay, never hidden live call. Curated dataset/check rules remain portable, separate from optional C# runner.

## Platform control workflows

Platform identity and metadata scope are distinct from tenant context. Platform administrator filters tenant/account/job metadata, previews scoped lifecycle action, confirms reason and expected version; server checks current grant, writes redacted audit and safely parks affected intake/dispatch. Tenant operator must recheck approval/versions before resume, no platform approval or target write.

Provider control: draft revision and show affected tenants, validate allowlisted adapter/model capabilities and credential reference, run replay and approved live/held-out gates, scope canary, promote with expected revision or roll back to compatible known-good config. Never use a live key in CI. New AI job resolves active revision; pinned jobs remain on eligible revision, revoked route disables new dispatch and retains unknown usage. Tenant admin may select approved local route/model or gateway alias/binding/caps only within platform allowance; direct monetary quota editable locally only for direct, Vectigal upstream controls read-only/hidden with reason and console link. See [platform administration](platform-administration.md).

## Trace a value

An auditor picks a record in the target and sees, for each field: the value, source file and row, transformation, mapping version, who accepted the mapping, AI proposal and evidence if there was one, approval, write attempts, and the last reconciliation result.

## Independently approved overlapping plans

A and B validate independently. After approval, A atomically owns the canonical target identity and persists Sending. B reaches the same identity and becomes Held, even if A's lease expires or A finishes with Unknown. The existing run/reconciliation screens show owner/uncertainty reason and safe next action (metadata only for platform). After authoritative effect and no-late-risk proof, A releases conditionally; B may proceed only with current plan/version/approval and fresh target proof. Two validated distinct target namespaces remain independent. No UI bypass and no new screen needed. [Contract](production-safety-contract.md#1-one-namespace-and-one-unresolved-business-effect).
