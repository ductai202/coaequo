# Migration execution and failure handling

Status: Proposed

## Plan states

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Validated: checks pass
    Validated --> Draft: edited
    Validated --> AwaitingApproval: approval requested
    AwaitingApproval --> Draft: rejected
    AwaitingApproval --> Validated: expired or withdrawn
    AwaitingApproval --> Approved: approved
    Approved --> Scheduled: start requested
    Approved --> Validated: approval stale
    Scheduled --> Running: worker starts
    Scheduled --> Validated: approval stale
    Running --> Paused: operator, or policy changed
    Paused --> Running: resumed, approval still valid
    Paused --> Paused: expired approval renewal requested or decided
    Running --> Cancelling: cancel requested
    Paused --> Cancelling: cancel requested
    Cancelling --> Cancelled: in-flight items resolved or reported
    Running --> Completed: every item applied or unchanged
    Running --> PartiallyCompleted: finished with unresolved items
    Running --> Failed: plan-level failure
    Draft --> Cancelled
    Validated --> Cancelled
    AwaitingApproval --> Cancelled
    Approved --> Cancelled
    Scheduled --> Cancelled
    Completed --> [*]
    PartiallyCompleted --> [*]
    Failed --> [*]
    Cancelled --> [*]
```

- Every plan needs approval in the first release. Skipping it for low-risk plans can be considered later.
- Stale means the approval expired, or the mapping, policy, or snapshot it covered changed. A changed source record affects only its own item, which is not written.
- When approval expires for a settled Paused plan with remaining Pending work, a current Engineer may request renewal of the exact unchanged validated scope. Check current source, mapping, policy and physical target pins; require no Sending or Unknown work and no unresolved effects. Persist the remaining scope at request; retain the old decision and the original approval on historical writes. An independent current Approver must approve the new request, and a current Operator must explicitly resume using the fresh plan version. Request and decision leave the plan Paused; they dispatch nothing. Duplicate or stale requests/decisions are rejected. Never replace an unexpired effective approval or open request; an expired undecided renewal may be superseded. Applied items are not repeated.
- A plan that has already written items can no longer be edited. An explicit renewal rejection vetoes the unchanged scope; it remains safely Paused, cannot be renewed or resumed, and may be explicitly cancelled with written items reported. Changed assumptions or a rejected scope require a separately validated child plan containing only authorized unresolved work, never a replacement approval on the old manifest. No approval shopping or expiry bypass.
- Slice 1 renewal is deliberately Paused-only. A generic Parked reason can combine approval expiry with a target contract or administrative/security hold; do not clear that hold via renewal. A typed, separately authorized recovery path is required to distinguish those cases. If a strict same-key replay is refused before its own send, retain any prior unresolved effect and owner; the refusal proves only that replay was not dispatched, not that an earlier attempt cannot commit.
- Terminal plans never reopen. A targeted retry creates a child plan containing only the unresolved items.
- `Failed` is for conditions that stop the whole plan, such as revoked target credentials. Items already sent are still resolved; unknowns remain reported, never silently success. A terminal plan's accounting includes all planned items. Operator review/reconciliation can resolve evidence for an Unknown item without reopening the terminal plan or mutating the target; retry only via a validated child plan and safe proof.

Each transition is one conditional update on the expected state and version, with its audit event in the same transaction.

## Batch and item states

| Batch | Meaning |
| --- | --- |
| `Pending` | Can be claimed |
| `Leased` | A worker owns it until `lease_until` |
| `RetryWait` | Can be claimed after `next_attempt_at` |
| `Done` | Every item has a final state |
| `DeadLettered` | Attempts exhausted; an operator must act |

| Item | Meaning |
| --- | --- |
| `Pending` | Not sent |
| `Sending` | Attempt recorded; outcome not yet known |
| `Applied` | The target confirmed it, or a lookup proved it |
| `Unchanged` | The target already held the same values |
| `Stale` | Source or target version changed; not written |
| `Blocked` | Its parent record is not migrated |
| `Held` | Canonical target identity busy/uncertain or ambiguous; no dispatch; reevaluate scope/version and approval only with proof |
| `Rejected` | The target refused it permanently |
| `Conflict` | The target holds unexpected values, or source rows disagree; not written |
| `Unknown` | The outcome could not be proven yet; still unknown after all lookups means an operator must decide |

## Processing a batch

1. **Claim** with `FOR UPDATE SKIP LOCKED`, set the lease, and increase `lease_epoch`. Commit.
2. **Recheck** plan state, approval, policy version, and current source versions.
3. **Record intent:** acquire the canonical target identity row, validate/persist effect ownership, exact approved digest and attempt together with `Sending` in a short scoped transaction. Competing item Held, no send. Commit.
4. **Dispatch** to the target with the stored idempotency key and expected version. Immediately before network send, recheck claimed lease epoch, plan state/approval and versions; use target-side fencing/idempotency or an actually exclusive/fenceable dispatcher where supported. No database transaction is open across the call.
5. **Record outcomes**, only if `lease_epoch` is still the one claimed. Commit.
6. **Acknowledge** the message.

The lease renews while the batch runs. A worker observing loss stops sending and cannot record outcomes; conditional epoch fences local updates. **A local lease is not a remote dispatch fence.** A zombie worker can pause after persisting Sending (even after its last lease check), then resume and send after expiry. Target-side fencing checked at commit, verified target idempotency contract or an independently enforced exclusive/fenceable dispatch boundary is needed to prevent the relevant external effect. Without it, assume former dispatcher can still send until proven terminated or isolated. New worker may inspect/reconcile but cannot send another non-idempotent request merely after expiry or negative lookup. Termination/isolation proves no future dispatch, not that an existing in-flight request cannot later commit; both proofs matter. Report unknown outcomes or race incidents, never describe local epoch as exactly-once protection.

A validated plan pins the target namespace, canonical business identity, operation, expected version and exact outbound payload digest. At Sending admission atomically claim the durable cross-plan arbitration row, assign the logical effect ID and store the attempt idempotency key bound to that effect and exact payload. Never regenerate the key for retries or use a different payload with it. Source hash alone cannot identify the mapped outbound effect. See [ADR 0040](adr/0040-target-effect-arbitration.md).

### Independent plans and identity arbitration

A plan/batch lease protects its own local state, not another plan targeting the same destination object. Enforce the [production safety contract](production-safety-contract.md#1-one-namespace-and-one-unresolved-business-effect) before every dispatch, through the same durable tenant + canonical target connection + entity + canonical business identity row. Persist active/uncertain effect ownership and Sending in the same transaction; contenders become Held, including independent/child/incremental plans. No release on lease expiry, cancellation, terminal state, key expiry or negative lookup alone. An observed matching record is not proof that no late conflicting operation remains. Reconcile to prove safe release; fresh approved/versioned operation or exact same-key retry only under the contract. No global exactly-once or external uncoordinated-writer guarantee.

## Crash windows

| Crash point | State left behind | Recovery |
| --- | --- | --- |
| After claim, before intent | Items `Pending` | Lease expires; another worker starts normally |
| After intent, before write; old worker may resume after lease expiry | Items `Sending`, possibly no effect yet | Resolve as uncertain; old dispatcher must be proven unable to send before non-idempotent repeat; lease alone not proof |
| After the write, before the outcome | Items `Sending`, target changed | Resolve as uncertain |
| After the outcome, before acknowledgment | Items final | The redelivered message finds nothing to do |

The second and third cases look identical from our side. That is why `Sending` is saved before the call.

### Resolving an uncertain item

- **Target honours idempotency keys:** within the target's verified retention and same key/payload semantics, recheck plan state, approval, policy/source/target versions before another dispatch, then retry **same stored key and payload**, not a new key. A lookup proving exact result can mark Applied without sending. After retention expiry, use outcome lookup and treat uncertain as non-idempotent.
- **Target lacks idempotency:** query by authoritative stable source external ID and expected operation/content/version under current access. Found matching expected effect: `Applied` with resolution evidence; found divergent/multiple records: `Conflict` and reconciliation; not found is not proof on an eventually consistent target. Wait at least contract maximum request/visibility bound and recheck. Retry only when ALL hold: documented authoritative absence; bounded completion/visibility contract proves any earlier in-flight request cannot still commit; proof old dispatchers cannot subsequently send (verified termination/isolation or effective target-side fencing/idempotency); current approval and versions allow dispatch. A local lease/epoch or unobserved worker is not dispatcher proof. Otherwise park `Unknown`, show operator evidence, no blind replay. Two negative lookups alone do not authorize a retry. [ADR 0036](adr/0036-uncertain-outcome-refinement.md) refines ADR 0006.

**Remaining uncertainty.** Without target idempotency/fencing/authoritative outcome contract, a late in-flight request may commit after timeout or a zombie dispatcher may send after negative lookup. Coaequo cannot promise exactly-once or safe resending in that case. Preserve written intent and unknown state; operator may investigate/reconcile, not authorize a blind second write. A targeted child plan still requires new validation/approval and safe proof before dispatch. Reconciliation detects late duplicates and reports them, never silently repairs. Cancellation or stale approval prohibits new authorized dispatch, not an authorized read to resolve prior effect. A previously checked/in-flight or zombie remote request cannot be recalled by a database lease; report and reconcile such effects, do not promise otherwise.

### Response lost after external write (P6/P8/P9/P48)

```mermaid
sequenceDiagram
    participant W as Worker
    participant D as PostgreSQL
    participant T as External LMS target
    participant O as Operator
    W->>D: Commit Sending, fixed key and payload hash
    W->>T: Conditional write
    T->>T: Business effect committed
    T--xW: Response lost
    W->>D: Persist uncertain outcome, no success claimed
    W->>T: Authoritative lookup with stored identity and version
    alt Exact expected effect proven
        T-->>W: Matching identity and values
        W->>D: Applied with outcome evidence
    else Proven absence and no old dispatcher or in-flight commit
        W->>D: Recheck approval and persist next attempt
        W->>T: Same key or authorized safe dispatch
    else Outcome remains ambiguous
        W->>D: Unknown remains, no blind repeat
        W-->>O: Review proof and reconcile
    end
```

A target/connector that cannot prove no late in-flight commit AND no old dispatcher can subsequently send must not enter safe-repeat branch on a non-idempotent target; target-side fencing or verified isolation can supply second proof, lease expiry cannot. Store read observations and reconciliation evidence; an operator cannot override data correctness simply by requesting a resend. Every new business mutation still needs current approval.

## Guarantees

| Statement | True? |
| --- | --- |
| Messages may arrive more than once | Yes, by design |
| Applying an item twice has one effect | Within verified key retention/semantics on target honoring idempotency (or equivalent proven target fence); local epoch alone cannot fence dispatch |
| The same holds without idempotency keys | No; it is detected, not prevented |
| The system executes exactly once across systems | Never claimed |

## Reconciliation

It reads the target again and compares it with the plan. It does not trust recorded outcomes. Checks cover counts, stable identifiers, field hashes of mapped fields, expected versions, references and duplicates; equal counts can conceal a missing/duplicate/changed pair. Assert planned items = applied + unchanged + stale + blocked + rejected + conflict + unknown + remaining (during run), account for every identity and never complete if unknown/remaining exists. Distinguish rejected/held/unknown from data loss, report all mismatches with plan/item/audit references. Reconciliation is deterministic; AI may only explain.

| Mismatch | Meaning |
| --- | --- |
| Missing | Expected record is not in the target |
| Duplicate | More than one target record for one source identity |
| Changed | Target differs from what was written |
| Stale | Source moved on after the snapshot |
| Unauthorized | A record or field changed outside the approved plan |
| Transformation error | Value differs from the DSL result |
| Unknown outcome | Item is still unresolved |

## Failure catalogue

Each row becomes an automated test that asserts the invariant, not a status code.

| ID | Failure | Expected behaviour | Slice |
| --- | --- | --- | --- |
| P1 | Duplicate source rows | Collapsed, or held as `Conflict`; counts add up | 1 |
| P2 | Import worker dies halfway | Resumes; no row lost or doubled | 1 |
| P3 | Duplicate message delivery | One effect | 1 |
| P4 | Two workers claim one batch | One wins | 1 |
| P5 | Worker killed before the write | Record written once | 1 |
| P6 | Target commits and response is lost, worker killed before outcome | Stored intent/key and lease recovery; same key/payload only within contract; one effect and reconciled item (idempotent target) | 1 |
| P7 | Worker stalls after Sending intent and last lease check, resumes after expiry before dispatch; also returns stale outcome | Stale local writes/outcomes refused; test target fence/idempotency if provided. Without target fence/proven isolation, no new non-idempotent dispatch while old worker may still send; park Unknown, reconcile. Lease cannot guarantee old remote send prevented | 1 |
| P8 | Target timeout, outcome unknown | Resolved by valid stored key or authoritative lookup; unknown if proof absent; plan not completed early, no blind replay | 1 |
| P9 | Target without idempotency; effect may arrive late | No repeat on ambiguous absence; outcome evidence or Unknown; forced duplicate detected and reported | 1 |
| P10 | RabbitMQ down | Work waits, then continues; sweep recovers lost signals | 1 |
| P11 | PostgreSQL down | No writes without recorded intent; clean recovery | 1 |
| P12 | Approval expired, stale, or decided twice | Not executed; one effective decision | 1 |
| P13 | Reviewer loses the role after approving | Execution refused | 1 |
| P14 | Cancel during a run | Stops at a batch boundary; written items reported | 1 |
| P15 | Cross-tenant request | Denied and audited | 1 |
| P16 | Policy changes during a run | Pauses and requires approval again | 2 |
| P17 | Parent record failed | Children blocked, then retried after the parent | 2 |
| P18 | LLM returns 429 or is down | Backoff, fallback, then rule-only | 3 |
| P19 | Invalid structured output | One repair, then a person | 3 |
| P20 | Concurrent calls near job/tenant reservation limits | No new attempt admitted if consumed plus outstanding plus requested reserve exceeds local cap; atomic reserve/settle. Remote actual usage above reserve is recorded as overrun and pauses affected calls (P38) | 3 |
| P21 | Model retired or its behaviour changes | Evaluation gate blocks the switch | 3 |
| P22 | Fabricated citation | Proposal invalidated | 4 |
| P23 | Superseded policy | Not used as current evidence | 4 |
| P24 | Document deleted during ingestion | Does not reappear | 4 |
| P25 | Prompt injection | No unauthorized read, no write | 4, 5 |
| P26 | Agent loops or calls tools wrongly | Ends at a limit, inconclusive | 5 |
| P27 | Worker dies during an investigation | Resumes within the original limits | 5 |
| P28 | Source API rate limit or timeout | Backs off and resumes from its position | 8 |
| P29 | Source changes while being read | Detected; snapshot not sealed as consistent | 8 |
| P30 | Pod terminated during a run | Graceful stop or lease recovery | 9 |
| P31 | One tenant uses up its Tollgate budget | AI stops for this tenant only; its migration and other tenants continue | 7 |
| P32 | Provider outcome unknown behind Tollgate | No automatic repeat; the person decides | 7 |
| P33 | Tollgate down, or its key revoked | AI is unavailable for the tenant, the reason is visible, and no direct call is made | 7 |
| P34 | Stream ends without its end mark | Never treated as a complete answer | 5, 7 |
| P35 | Recording is missing in the demonstration | Clear message; nothing is invented | 3 |
| P36 | Mandatory context exceeds window or output reserve | No oversized dispatch; independent split or typed abstention; required anchor/contradiction retained | 3 |
| P37 | Two concurrent attempts near job and tenant token/cost caps | Atomic reservation/release/settlement; retries need new reserve; no local reservation oversubscription, actual external overrun handled by P38 | 3, 5 |
| P38 | Provider call outcome/cost unknown or reported above reservation | No fake zero or blind repeat; outstanding/conservative charge, reconcile once; overrun disables affected new calls | 3, 7 |
| P39 | Oversized tool result, compaction/rewrite changes a code, negation, ID or evidence | Truncated typed result/ref, anchor validator refuses changed summary/rewrite; original evidence/abstain within scope | 4, 5 |
| P40 | Same mapping label from other tenant, schema, policy or audience in memory | Scoped candidate miss, no foreign evidence or automatic approval | 4, 5 |
| P41 | Precedent/approval/document revoked or stale during lookup; late worker returns | Eligibility/version/ACL rechecked at read and accept; no stale resurrection; re-review/manual | 4, 5 |
| P42 | Exact cache hit after access, model, schema/policy or prompt change | Version/scope miss or invalidation; revalidate candidate on any hit; no authority or double charge | 3 |
| P43 | Similar query with different field/code/negation or changed policy | Exact-anchor miss or rerank/fresh search; no final similar answer/merge; candidate experiment fails on dangerous false hit | 4 |
| P44 | Few-shot example shares held-out answer or family | Leakage validator blocks release; quarantine affected report and regenerate split/version; no live tuning | 3 |
| P45 | Tokenizer/provider limit drift or served model mismatch | Conservative cap or abstain; gate changed route/model; no silent model substitution | 3, 7 |
| P46 | Retry storm, cascading provider failure or cache stampede | Bound jittered attempts/concurrency, breaker, funded deadline/manual; no hidden direct fallback | 3, 7 |
| P47 | Stream truncated before final token or investigator crashes during step | Incomplete not a proposal; durable sequence/checkpoint and original limits; reconcile uncertain attempt | 5, 7 |
| P48 | Non-idempotent LMS commits, drops reply, lookup initially empty; variant zombie resumes after Sending and lease expiry before dispatch | No second dispatch on negative lookup or lease alone; require authoritative absence, no prior in-flight commit and proof old dispatcher fenced/terminated or target fence; otherwise park Unknown. Reconcile delayed/old-worker effect, no early Completed or false exactly-once claim | 1 |
| P49 | Equal record counts hide missing, duplicate or corrupted field/relationship | Deterministic identity/content/ref checks detect mismatch; every item accounted, no silent repair | 1, 2 |
| P50 | Shadow/canary candidate fails or kill switch asserted mid-attempt | Candidate not applied, new AI calls blocked, partial invalid, cost/audit retained, rule-only works and approved rollback | 3, 9 |
| P51 | Marker in prompt/tool/cache/secret appears in telemetry or metric labels grow | No raw content/auth secrets/high-cardinality IDs exported; scoped trace evidence and bounded label sets | 1, 3, 5 |
| P52 | Vulnerable dependency/missing SBOM or release gate/frozen recording failure | Release blocked, no fabricated report or live key in PR; remediate/retest then approve | 1, 3, 9 |
| P53 | Tenant role or forged scope invokes platform console/API; platform role tries raw records, prompts or tenant write | Denied by current server authorization and restricted DB projection; no wildcard tenant/impersonation, no data leak | 1 |
| P54 | Suspended tenant/account, revoked platform grant, concurrent lifecycle/self-grant command | New admission/unauthorized transition blocked; current session/grant recheck, scoped expected-version command+audit, no destructive deletion | 1 |
| P55 | Platform pauses job after Sending or with unknown outcome | Park new intake/dispatch, retain prior/unknown state and proof; no blind resend, approval bypass or platform auto-resume | 1, 9 |
| P56 | Two provider revisions promoted concurrently, failed gate/canary or incompatible model/window/endpoint | Only reviewed compatible scoped revision CAS activates; unsafe gate blocked, no SSRF/hidden model swap; prior revision or rule-only | 3, 9 |
| P57 | Provider/model credential rotation/revocation or config change while AI job is in flight | New job active revision; running pinned if eligible or pauses; old attempt/usage retained; no secret exposure, no late unauthorized result, no business approval rewrite | 3 |
| P58 | Tenant selects disallowed provider/model/route, foreign credential or over cap; stale response cache | Reject outside explicit allowance, isolate caps/namespace and recheck current auth/config, never reuse decision or stale result | 3, 7 |
| P59 | Tollgate outage/revoke during switch, attempt cost unknown | No direct fallback; retain outstanding usage; explicit newly authorized route and new job for future attempts only | 7 |
| P60 | Scoped canary/kill/rollback or credential failure in tenant A while B runs | Only affected scope stops/reverts; verify pinned/in-flight outcome evidence, no silent broad rollout or cap reset; deterministic migration unaffected by AI-only control | 3, 7, 9 |
| P61 | Independent overlapping plans on same identity; late commit/old sender and distinct payload | One unresolved durable owner, B dispatch count zero while A uncertain; actual target effects asserted, proof-only release and fresh validation | 1, 2, 8, 9, 10 |
| P62 | Same stored key with changed payload; new plan or alias tries bypass | Reject altered digest/key and unresolved re-claim, hold until proof; same-effect retry only within verified contract | 1, 2, 8 |
| P63 | Same numeric ID in two registered destination namespaces; foreign or ambiguous alias | Links/approval/attempt/readback isolated by verified target namespace, ambiguous identities held | 1, 2, 8 |
| P64 | Broker down, PG healthy, worker restart and lost/duplicate notification | Degraded signaling, safe API reads/control and bounded admission/PG sweeps; no lost/duplicate effect | 1, 9 |
| P65 | Discovery, pooled connection A then B/rollback/no scope | Metadata-only bootstrap, fresh tenant transaction, no global BYPASSRLS or leak, claim stays scoped | 1, 9 |
| P66 | A backlog/slow target, B small job, 1/2/4 workers | B progress, bounded quotas/pool/queue, scoped overload, measured p95/queue drain/resources | 1, 9 |
| P67 | PITR before external commit/unknown bill, missing object, stale revoked access | Outbound quarantine survives restart, validate manifest, recover or hold effects/usage/revoke; independent scoped release only with proof, record RPO/RTO | 9 |
| P68 | Known-bad direct/transitive module dependency or writer reachable via AI DI registry | Static rejection and actual composition proof, core succeeds AI-off; no arbitrary in-process sandbox claim | 1, 3, 9 |
| P69 | Direct and Vectigal route controls conflict, tenant selects foreign gateway alias or application key, or gateway UI/API tries upstream mutation | One scoped route CAS; direct standalone owns its controls; Vectigal route owns local binding/caps only and rejects upstream control, dual budget/cache/retry, foreign alias/key and silent direct fallback; replay remains offline | 3, 7, 9 |
| P70 | Observed gateway policy/capability/model changes across steps, fallback prior to committed output, missing/untrustworthy served identity or unknown billed outcome | Pin local config only; record trustworthy request/policy/actual identity evidence or explicit unknown, recheck eligibility/alias and compatibility, pause/abstain on incompatible/unproven drift; preserve past usage/attempt history, no hidden replay/direct switch | 7, 9 |
