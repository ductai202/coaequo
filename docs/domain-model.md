# Domain model and database schema

Status: domain planning model; actual S01 schema 010 and verified code are authoritative. [ADR0045](adr/0045-multi-entity-execution-contract.md) supersedes proposed link/plan ownership and V2 scope assumptions; [ADR0046](adr/0046-retrieval-activation-and-immutable-facts.md) pins retrieval/explanation evidence; [ADR0047](adr/0047-source-acquisition-boundary.md) separates external source acquisition. Future schema changes unrun.

## Aggregates

| Aggregate | Contains | Key invariant |
| --- | --- | --- |
| Tenant | Users, roles, policy settings | Tenant content never readable across tenants; explicit platform metadata projection only |
| System connection | Kind (source or target), settings, secret reference | Secrets are referenced, never stored in the row |
| Dataset | Schema snapshots, record snapshots, profiles | A sealed snapshot never changes |
| Mapping definition | Mapping versions, field mappings | A published version never changes |
| Conflict case | Investigations, evidence, resolution | Only a person or a deterministic rule closes a case |
| Migration plan | Items, batches, attempts | State changes only through the [state machine](migration-execution.md) |
| Approval request | Decisions | Bound to one content hash; at most one effective decision |
| Reconciliation run | Mismatches | Computed by deterministic code only |
| Knowledge document | Versions, sections, chunks, embeddings | Only active versions are retrievable |
| Domain precedent | Immutable versions, decision/evidence provenance and eligibility | Human-reviewed candidate only, exact current scope, no write authority |
| Model request / investigation | Context manifest, artifact refs, steps, pinned provider/route revision and attempt ledger | Atomic bounded reservation, durable usage, one terminal settlement per attempt |
| Platform directory | Platform grants, tenant/account lifecycle and job metadata | Explicit platform scope; no tenant-content or migration authority |
| Provider registry | Immutable model/config and tenant route revisions, active pointers, scoped rollout and credential refs | Atomic gated activation, pinned jobs, no secret readback or hidden substitution |

AI proposal, validation result, approved plan, and execution command are four separate records. None is an updated copy of another, so the history of a decision survives.

## Relationships

```mermaid
erDiagram
    TENANT ||--o{ SYSTEM_CONNECTION : owns
    SYSTEM_CONNECTION ||--o{ DATASET : provides
    DATASET ||--o{ SNAPSHOT : versions
    SNAPSHOT ||--|| SCHEMA_SNAPSHOT : describes
    SNAPSHOT ||--o{ SOURCE_RECORD : contains
    MAPPING_DEFINITION ||--o{ MAPPING_VERSION : versions
    MAPPING_VERSION ||--o{ FIELD_MAPPING : contains
    FIELD_MAPPING }o--o| AI_PROPOSAL : "may come from"
    MIGRATION_PLAN }o--|| SNAPSHOT : reads
    MIGRATION_PLAN }o--|| MAPPING_VERSION : applies
    MIGRATION_PLAN ||--o{ MIGRATION_BATCH : "split into"
    MIGRATION_BATCH ||--o{ MIGRATION_ITEM : contains
    MIGRATION_ITEM ||--o{ WRITE_ATTEMPT : records
    MIGRATION_PLAN ||--o{ APPROVAL_REQUEST : needs
    MIGRATION_PLAN ||--o{ RECONCILIATION_RUN : "verified by"
    RECONCILIATION_RUN ||--o{ MISMATCH : finds
    CONFLICT_CASE ||--o{ AI_INVESTIGATION : "studied by"
    AI_INVESTIGATION ||--o{ EVIDENCE : cites
    KNOWLEDGE_DOCUMENT ||--o{ DOCUMENT_VERSION : versions
    DOCUMENT_VERSION ||--o{ DOCUMENT_SECTION : "split into"
    DOCUMENT_SECTION ||--o{ DOCUMENT_CHUNK : "split into"
```

## Tables

One PostgreSQL database with one schema per module. Every tenant-owned table has `tenant_id`, and it leads primary lookup indexes. Composite tenant/entity references prevent cross-tenant FK associations as well as scoped queries and RLS. Timestamps are `timestamptz`. Mutable rows have a `version` for optimistic concurrency. Context, memory and cache tables below are proposals created only in the slice that needs them; no new service.

### `sources`

| Table | Important columns | Constraints |
| --- | --- | --- |
| `system_connection` | `kind`, `connector_type`, `settings jsonb`, `secret_ref` | Unique name per tenant |
| `dataset` | `connection_id`, `entity_type` | |
| `snapshot` | `dataset_id`, `sequence`, `content_hash`, `state`, `row_count`, `resume_position` | Unique (`dataset_id`, `sequence`) |
| `schema_field` | `snapshot_id`, `name`, `ordinal`, `inferred_type`, `nullable` | Unique (`snapshot_id`, `name`) |
| `source_record` | `snapshot_id`, `row_number`, `external_id`, `source_version`, `payload jsonb`, `content_hash` | Unique (`snapshot_id`, `row_number`) |
| `rejected_row` | `snapshot_id`, `row_number`, `reason_code` | Unique (`snapshot_id`, `row_number`) |
| `field_profile` | `field_id`, null, empty, and distinct counts, `key_candidate` | One per field |

`source_record` is partitioned by snapshot if measurements show that retention deletes are a problem.

### `mapping`

| Table | Important columns | Constraints |
| --- | --- | --- |
| `mapping_definition` | `dataset_id`, `target_entity` | |
| `mapping_version` | `definition_id`, `number`, `state`, `content_hash` | Unique (`definition_id`, `number`) |
| `field_mapping` | `source_field_id`, `target_field`, `transform jsonb`, `origin`, `risk`, `review_state` | Unique (`version_id`, `target_field`) |

### `ai`

| Table | Important columns | Constraints |
| --- | --- | --- |
| `tenant_ai_route` (authorized read projection of `platform.active_route`) | `route_revision_id`, tenant/purpose, policy epoch; immutable revision retains explicit `direct`, `tollgate` or `replay`, registered direct provider/config ID and allowed direct model OR gateway binding/authorized alias+compatible capability contract ref, or replay fixture revision; local caps | One authoritative active pointer in `platform.active_route`, unique tenant/purpose; no second writable pointer; tenant admin only within platform allowance |
| `ai_call` | `purpose`, `route`, `gateway_request_id`, `trace_id`, requested and resolved provider/model, pinned local route/direct-provider revision or gateway-binding revision IDs and used credential version ref, observed gateway policy version/time, requested alias and independently trustworthy resolved identity or unknown, ledger evidence ref/usage quality, `prompt_version`, `context_manifest_id`, token estimates/reported usage, `cost`, `usage_state`, `latency_ms`, `outcome` | One attempt identity; no prompt content by default |
| `context_manifest` | `purpose`, scope/input/content hashes, source/target schema, policy/ACL epochs, builder/output/tool/example versions, evidence/artifact IDs, window, count method, estimate, output reserve, omit/truncation reason | Immutable after dispatch; no raw prompt; refs reauthorized on use |
| `context_artifact` | job or `investigation_id`, `step`, `kind`, `reference`, `content_hash`, `access_scope`, `expires_at`, bounded masked payload or existing source reference | Short retention, tenant/case-auth read only; tombstone after revoke/delete; no hidden reasoning |
| `ai_proposal` | `kind`, `payload jsonb`, `model_confidence`, `validation_state`, `ai_call_id` | |
| `investigation` | `case_id`, `state`, immutable limits, consumed and outstanding usage, `lease_epoch`, `checkpoint jsonb`, next step | One active per case (partial unique index); structured observation/evidence IDs and pending attempts, no reset of usage after resume |
| `tool_call` | `investigation_id`, `sequence`, `tool`, `arguments_hash`, `outcome`, `duration_ms` | Unique (`investigation_id`, `sequence`) |
| `evidence` | `investigation_id`, `kind`, `reference`, `content_hash` | Reference resolved by the server |
| `tenant_budget_ledger` | `month`, consumed, outstanding, cap, version | Direct route only; unique tenant/month; fixed lock order with job row |
| `budget_reservation` | `attempt_id`, job/investigation ID, month, reserved tokens/currency, actual tokens/currency, `state` (`Reserved`, `Dispatched`, `Settled`, `Unknown`, `CancelledBeforeDispatch`), usage evidence ref, lease/settled timestamp | Unique attempt; atomic job cap all live routes; direct tenant currency cap only; unknown reserves survive lease expiry; terminal settlement idempotent |
| `response_cache` | `key_hash`, exact scope/dependency epochs/version hashes, bounded candidate response, evidence refs, created/expiry | Primary key (`tenant_id`, `key_hash`); direct only; scope reauth, TTL/version miss; never decision/approval |

### `knowledge`

| Table | Important columns | Constraints |
| --- | --- | --- |
| `document` | `title`, `access_scope`, `deleted_at` | |
| `document_version` | `document_id`, `number`, `state`, `effective_from`, `superseded_by`, `content_hash` | One active per document (partial unique index) |
| `document_section` | `version_id`, `ordinal`, `heading_path`, `text` | Unique (`version_id`, `ordinal`) |
| `document_chunk` | `version_id`, `section_id`, `ordinal`, `location`, `context`, `text`, `search_vector tsvector` | Unique (`version_id`, `ordinal`) |
| `chunk_embedding` | `chunk_id`, `embedding_model`, `embedding vector` | Unique (`chunk_id`, `embedding_model`) |

Keeping embeddings apart from chunks lets a new embedding model be built and evaluated beside the current one.

### Scoped precedents and retrieval candidate experiment (slice 4, optional)

| Table | Important columns | Constraints |
| --- | --- | --- |
| `mapping.domain_precedent` | decision/resolution ref, kind, source and target connection/entity, schema hashes, policy/DSL versions, allowed scope, dependency/ACL epoch, content hash, provenance/evidence IDs, reviewer, version, state, effective/expiry | Unique tenant + decision/scope + version; active version partial unique; promotion/revoke audited, no automatic model write; FK tenant-safe |
| `knowledge.candidate_cache` | exact scope/config fingerprint, safe normalized query representation/embedding hash and version, preserved anchor hash, candidate chunk IDs, expiry, dependency epoch | Experiment OFF by default; no raw record facts/final responses; tenant/authorization/version rechecked; candidate IDs only |

Permission/dependency changes, document deletion and precedent revocation advance the relevant current namespace/epoch in the authoritative transaction. Old rows are ineligible immediately, then retention cleanup removes content. Fresh admission and proposal acceptance reread current dependencies. An old worker cannot insert into a newer epoch. See [context design](context-engineering.md).

```mermaid
erDiagram
    AI_CALL }o--|| CONTEXT_MANIFEST : packed_by
    AI_CALL ||--o| BUDGET_RESERVATION : accounts_for
    AI_INVESTIGATION ||--o{ CONTEXT_ARTIFACT : references
    DOMAIN_PRECEDENT }o--|| HUMAN_DECISION : derives_from
    DOMAIN_PRECEDENT ||--o{ PRECEDENT_EVIDENCE_REF : cites
    RETRIEVAL_CANDIDATE_CACHE ||--o{ CACHE_CHUNK_REF : seeds
```

Diagram shows logical references, not extra required join tables at slice 1. Tenant-safe FK/reference and RLS tests are required for every introduced table.

### `execution`

| Table | Important columns | Constraints |
| --- | --- | --- |
| `entity_link` (existing execution authority, extend 007) | tenant, canonical namespace, entity kind, stable source connection/external ID, target identity/ID/version, provenance | One typed source link/namespace, collision held; no competing mapping-owned table or relink by similarity |
| V2 bundle / member (proposed 011) | immutable normalized member/role/snapshot/source/entity/schema and mapping pins, evidence-only member marker, manifest digest, hash contract | Exact tenant/member FK and immutable manifest; V1 legacy pins OR V2 bundle never fake primary; V2 per-member row uniqueness |
| V2 dependency / successor transfer (proposed 014) | typed parent item/link and expected target version, current policy, predecessor and provably never-sent item reference | Acyclic/scoped; target commit-time ref proof or Hold, one guarded immutable transfer; old effects and 010 same-scope renewal stay historical |
| `migration_plan` | `state`, `snapshot_id`, `target_connection_id`, `identity_contract_revision`, `mapping_version_id`, `policy_version`, `content_hash`, `parent_plan_id` | hash binds target namespace and approved effect digests |
| `migration_batch` | `plan_id`, `ordinal`, `state`, `lease_owner`, `lease_until`, `lease_epoch`, `attempts`, `next_attempt_at` | Unique (`plan_id`, `ordinal`) |
| `migration_item` | `plan_id`, `batch_id`, `source_record_id`, `target_connection_id`, `entity_type`, `canonical_target_identity`, `operation`, `expected_target_version`, `approved_payload_digest`, `effect_id` (nullable before claim), `state`, `target_id` | Unique (`plan_id`, `source_record_id`); scope and digest immutable once validated |
| `write_attempt` | `item_id`, `effect_id`, `target_connection_id`, `number`, `lease_epoch`, approved outbound payload digest, stored key/expected version, `started_at`, `finished_at`, `outcome`, target response/status reference, resolution evidence/ref, unknown reason | Unique (`item_id`, `number`); no blind repeat based on timeout/negative lookup, see [execution](migration-execution.md) |
| `target_identity_owner` | `target_connection_id`, `entity_type`, `canonical_target_identity`, `active_effect_id`, `state`, `version` | Unique tenant + target connection + entity + identity; durable active/uncertain ownership |
| `target_effect` | immutable effect ID, owner key, validated plan/item/approval refs, operation, expected version, exact payload digest, stored attempt key, retention/contract revision, outcome evidence | Unique effect ID and target-scoped key; only one active owner; proof/conditional release |
| `work_discovery` | tenant + work kind, bounded eligibility/age metadata | Metadata-only projection, no payload, not claim authority |
| `admission_slot` | tenant/target/work kind, lease, queue/active counters, version | Shared durable bounded quotas; scheduling slot expiry does not release effect |

See [production safety contract](production-safety-contract.md) for lock ordering, proof-only release, target identity mapping/alias and recovery quarantine. Tenant-first composite FKs include destination scope; backup/retention preserves unresolved effect and key tombstones. Target `system_connection` represents canonical validated destination namespace; endpoint aliases cannot create independent write authority.

### `review`

| Table | Important columns | Constraints |
| --- | --- | --- |
| `conflict_case` | `kind`, `state`, `resolution`, `resolved_by` | |
| `approval_request` | `subject_type`, `subject_id`, `subject_hash`, `policy_version`, `requested_by`, `expires_at`, `state` | One open per subject hash (partial unique index) |
| `approval_decision` | `request_id`, `decided_by`, `decision`, `reason` | Unique (`request_id`) |

### `reconciliation` and `audit`

| Table | Important columns | Constraints |
| --- | --- | --- |
| `reconciliation_run` | `plan_id`, `state`, expected and actual counts | |
| `mismatch` | `run_id`, `item_id`, `kind`, `field`, `state` | |
| `audit_event` | `actor`, `action`, `subject`, `correlation_id`, `details jsonb`, `occurred_at` | The application role can insert and read, not update or delete |

### `access`

| Table | Important columns | Constraints |
| --- | --- | --- |
| `tenant` | `name`, `settings jsonb` | |
| `membership` | `tenant_id`, `issuer`, `subject`, `role` | Unique (`tenant_id`, `issuer`, `subject`, `role`) |
| `session` | `id_hash`, `issuer`, `subject`, `expires_at` | Only the hash of the session ID is stored |

## Platform control plane

Proposed additions (slices 1, 3, 7, 9), not tenant payload tables. No global tenant bypass and no raw learner/prompt access. Authorization and constrained SQL projections/DB grants limit the platform connection; ordinary tenant paths retain RLS. See [platform administration](platform-administration.md).

| Table | Important columns | Constraints |
| --- | --- | --- |
| `platform.platform_grant` | issuer, subject, role, status, grantor, expires/revoked time, reason | Role `platform_superadmin`; no self-grant, current grant checked; audited independent provisioning |
| `platform.account_directory` | opaque subject ref, approved display label, lifecycle status, membership summary, version | No credentials, raw profile/session/token; role assignments separate from platform grants |
| `platform.job_status` (restricted view/projection) | tenant/job opaque refs, kind, state, age, safe reason category, counts, correlation ID, updated time | Metadata-only, no payload/learner/raw traces; scoped paging; current projection version |
| `platform.provider_config_revision` (Direct upstream configuration only) | provider/adapter, endpoint allowlist ref, requested model ID, verified capability/window/tokenizer/cost/rate policy refs, scoped credential reference, state, predecessor, gate report digest | Immutable config body, state transition audit; no arbitrary URL/secret stored; only approved revisions eligible |
| `platform.credential_version` | restricted secret store ref, adapter/identity/scope, status, activated/revoked time, rotation receipts | Write-only input, raw secret never stored/displayed; opaque ref limited to worker adapter |
| `platform.route_policy_revision` | tenant/purpose, route, direct provider/config revision and allowed model/fallback OR gateway binding/allowed alias and verified compatible contract OR replay fixture, caps, epoch, predecessor, rollout scope/state/gate refs | Immutable body; tenant-safe explicit route; no direct fallback for Tollgate/replay |
| `platform.active_route` | tenant/purpose, active revision, kill flags, epoch, version | Sole authoritative active pointer unique tenant/purpose, CAS promotion/rollback, atomic audit/invalidation; binding/credential revisions are immutable references, not second active route |
| `platform.control_audit` | actor/role/scope, explicit target, action, prior/new metadata refs, reason, correlation/command key, time | append-only, redacted, idempotency per authorized command; no raw prompt/key |

`access.tenant` and account lifecycle have explicit enabled/suspended state; grant/session status rechecked per authorization. AI jobs/attempts hold pinned revision and usage data; immutable past approvals/target write history stay unchanged by AI config. A revoked config/credential/route stops new dispatch and unsafe result admission, retains pending billing. No shared gateway database or mirrored authoritative provider policy/ledger. Gateway observed policy version/resolved identities are attempt evidence, not editable registry state or a remote pin; scope to binding and request, retain unknown when unproven. See [ADR 0044](adr/0044-vectigal-control-ownership.md). A platform incident park never transforms unknown target writes into completed/failed or grants resume rights.

CAP manages its own published and received message tables.
