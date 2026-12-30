# Threat model

Status: Proposed

## Trust boundaries

| Input | Trust |
| --- | --- |
| Source records, uploaded files, documents | Untrusted data, including any text that looks like instructions |
| Model output | Untrusted; validated like user input |
| Source and target API responses | Untrusted; validated and size-limited |
| Authenticated users | Trusted only for the actions their role allows now |
| Prior domain precedent, cache result, example, checkpoint and rewrite | Untrusted candidate/data; current authorization, evidence and versions remain authoritative; never an approval or decision |
| Provider usage or resolved model claims | Validate against requested route/model and account evidence; uncertainty retained, not assumed free |

The important assumption is that prompt injection will sometimes succeed. The design therefore limits what a manipulated model can reach, instead of relying on it to refuse.

## Threats

| ID | Threat | Main defence | Proof |
| --- | --- | --- | --- |
| T1 | Instructions hidden in a policy document | Model has no write tools; output is validated and reviewed | Adversarial documents in the golden dataset |
| T2 | Instructions hidden in a source record | Same, with record values passed as delimited data | Adversarial records in the golden dataset |
| T3 | Injected text persuades the reviewer | Interface separates model text from verified evidence and check results | UI test and manual review |
| T4 | Retrieval returns another tenant's text | Tenant filter inside the query, plus row-level security | Integration test with two tenants |
| T5 | Tool called for a record outside the case | Scope from server context | Tool authorization tests |
| T6 | Personal data sent to the provider | Masking by field classification; samples minimized | Test inspects the outgoing request |
| T7 | Data leaks through links or images in model text | Rendered as plain text; no remote content | UI test |
| T8 | Connector used to reach internal services (SSRF) | Host allowlist, resolved-address check, no redirects to private ranges | Tests with private and rebinding addresses |
| T9 | Credentials exposed | Secret references, redaction, write-only API fields | Log scan in integration tests |
| T10 | Malicious file: zip bomb, huge field, formula | Size and ratio limits, streaming parser, escaped export | Parser tests |
| T11 | Unsafe transformation | Fixed DSL; no expressions, SQL, or scripts | DSL validation tests |
| T12 | Approval reused after a change | Approval bound to a content hash and rechecked per batch | Stale approval tests |
| T13 | Self-approval, or approval after losing the role | Role and requester checked at decision and before execution | Authorization tests |
| T14 | Runaway AI cost | Budgets, quotas, agent limits | Concurrency test on the budget |
| T15 | Audit history altered | Application role cannot update or delete events | Permission test |
| T16 | One customer uses the Tollgate key of another | Key chosen by the server from the tenant, stored as a secret, never sent to the browser | Two tenants with two keys in the integration test |
| T17 | Embedding model file replaced | Hash pinned in the repository and checked before loading | Changed file is refused |
| T18 | Recorded answers taken for live ones, or containing real data | Label in the interface, synthetic data only, replay is off outside the sample tenant | Browser test and a scan of the recordings |
| T19 | Forged request with the session of a signed-in person | `SameSite=Strict` cookie and a required header | Request without the header is refused |
| T20 | Oversized/rewritten context drops required identity, constraint or contradiction | Deterministic pack, output reserve, typed abstention, immutable evidence IDs and anchor validation | P36/P39/P45 EN/VI adversarial long case |
| T21 | Job cap reset or reservation oversubscription; unknown/overrun bill erased | Atomic local admission, durable limits/unknown reserve; actual overrun recorded and affected calls paused, no auto duplicate dispatch | P20/P37/P38/P46/P47 |
| T22 | Foreign tenant, different schema/policy/ACL or stale approved precedent | Exact scope and RLS, human promotion/revocation, current evidence/epoch recheck, no silent acceptance | P40/P41, role/ACL change and late worker |
| T23 | Exact cache leaks access or stale key after mutable version | Full scope/config/input key plus actual authorization/dependency validation, transactional namespace invalidation, candidate only | P42, hit after permission/policy changes |
| T24 | Similar query mistaken for correct mapping/merge | Semantic cache candidates only OFF by default; exact anchors, current retrieval/rerank/citation, fresh fallback | P43 near-match wrong rule, negation and stale version |
| T25 | Poisoned few-shot or held-out label leakage | Synthetic curated reviewed dev-only manifest, family overlap checks, exclude raw expected labels from model and tools | P44, tampered manifest/near-duplicate families |
| T26 | Uncertain target write or zombie after lease expiry causes duplicate/hidden loss | Persist intent/key; local epoch fences DB only. Proven key/fence or authoritative absence plus no old dispatcher/future in-flight commit, otherwise park Unknown; reconcile identity/content/relationships | P6/P7/P8/P9/P48/P49 |
| T27 | Partial stream, provider drift/substitution or shadow proposal displayed as approved | Complete parsed validated results only, pinned model/route, gated rollout, no model write tools, safe kill switch | P21/P34/P45/P47/P50 |
| T28 | Dependency/model/artifact supply-chain issue, protected logs/labels leaked | Pin versions/hash/licences, dependency/secret scan, SBOM release gate, enforce redaction/access and bounded metric labels | P51/P52 |
| T29 | Tenant admin elevates to platform or platform grants itself tenant powers | Separate current role/grant/session and restricted projection; deny by default, no self-grant, audited scoped administration | P53/P54 |
| T30 | Cross-tenant metadata view leaks raw data, prompts, credentials, unrestricted traces | Column allowlist, metadata-only DB grants, bounded filter/export, permission test and redaction markers | P53/P51 |
| T31 | Platform suspension/job pause bypasses approval or replays uncertain write | Park only; no platform target write, retain unknown/in-flight evidence and scoped audit, tenant reapproval/resume rules | P54/P55 |
| T32 | Arbitrary provider URL/redirect/secret ref, credential material leaked | Registered adapter allowlisted egress, TLS, write-only rotation, ref access bound to worker and scope, redacted audit | P56/P57/P58 |
| T33 | Stale concurrent/ungated provider config promotion, wrong served model, revoked route | Immutable config and route revisions, gate report/CAS, pinned job and current eligibility, no silent substitution | P56/P57 |
| T34 | Wrong tenant gateway key/route or quota bypass on provider switch, stale cache | Explicit per-tenant binding, no Tollgate direct fallback, scoped epochs/budgets and unknown charge retained | P58/P59 |
| T35 | Global blast radius from canary, kill or rollback and late provider response | Explicit tenant/purpose scope, current disable gate, provenance and cost retained, restricted redacted audit | P60 |
| T36 | Independent plan/new key bypasses unresolved target effect | Durable canonical target identity owner, exact digest/key, proof-only release | P61/P62 |
| T37 | Target alias or reused numeric identity links wrong destination | Validated canonical connector namespace, target-scoped FK/link/approval and hold ambiguity | P63 |
| T38 | Global discovery or pooled transaction leaks another tenant | Metadata-only grant, fresh scoped transaction, nonowner RLS; no global bypass | P65 |
| T39 | Saturated tenant, slow target or broker outage denies all tenants/control | Fair bounded shared quotas, bounded pools, degraded broker and protected control | P64/P66 |
| T40 | Restore resurrects stale grant or loses proof/billing and replays writes | Independent quarantine, object/remote/current-access verification and scoped reviewed release | P67 |
| T41 | AI reaches write via helper/DI or registry despite namespaces | Known-bad static fixture and actual composed capability checks; rule-only core | P68 |
| T42 | Two control planes mutate upstream routing/credentials or double-admit/spend/retry; foreign gateway alias/key | Mode-specific API authorization and single scoped CAS route; Vectigal owns upstream controls/billing, Coaequo local binding/caps only; no admin/global key, remote write or direct cache/fallback | P69 |
| T43 | Client asserts pinned gateway deployment/policy or labels an untrusted header as actual served model; drift or unknown cost discarded | Pin only local revision, independently verify alias/capability, record observed policy/request/time and trustworthy served/ledger evidence or unknown, gate continuation or abstain; no hidden retry or rewritten history | P70 |

Row-level security is a second defence. Tenant application queries still filter by tenant. The platform plane has a separate metadata-only projection and explicit grants, no raw tenant table/RLS-bypass connection or default impersonation. See [platform administration](platform-administration.md).

## Data handling

- Fields are classified as public, internal, or personal when a schema is reviewed. An unclassified field is treated as personal.
- Prompt and response content is stored only when a tenant enables it for debugging, with short retention. Operational checkpoint stores bounded typed masked observations and authorized content-addressed evidence refs, not full history or hidden reasoning. Cache/precedent and examples store only approved reusable safe data under retention; deletion/revocation/ACL change invalidates namespace immediately and prevents use of summaries or late job output. Keep restricted tombstone/lineage without deleted raw content.
- Connections use TLS outside local development.
- Errors returned to users carry a correlation ID, not internal detail.
- All development and test data is synthetic. Protected held-out labels never enter prompts, cache/memory or few-shot examples; provenance and scenario-family splits checked. No user data, raw record values or secrets in exported telemetry/reports, no high-cardinality identity labels. See [operations](operations.md).

## Accepted risks

- A database administrator can alter audit rows. Tamper-evident storage is out of scope.
- Masking relies on classification. Personal data in a free-text field may be missed, so free-text fields are not sent to the model by default.
