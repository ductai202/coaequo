# Post-Slice 1 baseline, decision and acceptance gates

Date: 2026-12-31. Owner approved the post-S01 review direction; this is an implementation planning refinement, not new application evidence or approval of live providers/real customer data. Review baseline main `eef8d27`, schema migration 010.

## Baseline evidence, limitations and handoff

See [slice1-verification](../../runbooks/slice1-verification.md), [CI at 5625c4b](https://github.com/ductai202/coaequo/actions/runs/52880839634), [CI at eef8d27](https://github.com/ductai202/coaequo/actions/runs/52881458230). The current evidence supports synthetic S01 acceptance and continuing deterministic S02 preflight, not a general production readiness assertion.

| Scope | Observed | Remains unproven / further gates |
| --- | --- | --- |
| Learner end-to-end 100k | 96,954 eligible applied/matched, 3,046 held; zero missing/changed/duplicate/unknown/pending/sending/rejected. Final NeedsReconciliation due held. | No LMS real data, multi-entity references or future entity quality implied. |
| Approval and trace | 62,369 historical writes original approval, 34,585 renewed; immutable membership, independent reviewer/operator, 60/60 independently sampled field comparisons. 009→010 populated upgrade proved, original runner report has obsolete trace assertion failure, read-only proof passes separately. | Policy change revalidation/successor, mixed snapshots/typed references, parent atomicity unrun. No automatic retry/undo. |
| Load | 10k end-to-end execution 627.562 s, 100k cumulative execution 6,682.627 s including 1,380.757 s cooling; observed 5,301.870 s excluding cooling, not uninterrupted CPU time or SLO. Source-only 100k load has separate measurement, not target throughput. Container observations sampled, not true peak/p95. | Tenant B wait, queue age, interactive p95, actual target latency/IO/pool contention, 1/2/4-worker sustained fairness and 1m optional capacity unrun. |
| CI | 82 native, 6 Vitest, 30 controlled Playwright, 3 real authenticated synthetic-stack cases (121), lock/compile/license/privacy/SBOM hosted green; Linux startup reset and missing generated browser credentials were fixed and real smoke retained. | All future slices, comprehensive image/secret scanning, deployment/DR/pilot unrun. |
| Portable eval | Draft 20 dev/0 held-out, independent authored fixture/rules/schema + contract/grader self-check. | M1 actual app rule eval, proposed 240-field corpus, held-out, AI/RAG/investigation scores and performance/cost unrun. No score implied by 100k write accounting. |
| Backup/privacy | Backup/listing/hash only (not restore); scoped synthetic marker tests zero after targeted log fix; old report and followups preserved. | Full log/channel privacy, restore/PITR, retention/revocation, real provider usage and HA unrun. |

### Evidence ownership and remaining scope (not blanket checklist)

- P1/P2: duplicate/conflict holds and `ImportResumeTests` real PostgreSQL/SeaweedFS checkpoint injection; exact large source accounting. Process kill of deployed worker at every boundary is not proven by injected stop; retain later rehearsal.
- P3-P9/P48/P61/P62/P63: `CrossPlanArbitrationTests`, `TargetContractTests`, `ApprovalRenewalTests.Refused_exact_replay_preserves_original_uncertainty_and_owner_until_readback` exercise durable owner, stale epoch, exact key, simulated lost reply/late weak effect and destination split. Prior test proves scoped effects, not all actual worker/process-death scenarios or remote production semantics.
- P10/P64: `DegradedWorkAdmissionTests` genuine broker failure/sweep/restart. P11: readiness denial without PG; outage during every actual commit boundary remains separate.
- P12/P13/P15/P65: real auth + approval cases, 010 expiry and rejection veto, role/tenant/pooled scope tests. P14: 100k guarded pause/resume accounting; do not equate pause with exhaustive cancel/fault matrix.
- P49: accounting/readback/trace and oracle unit/regression evidence at learner scope; extend relational mismatch/duplicates/reference diff with S02/S08.
- P51/P52: scoped marker privacy and hosted lock/license/privacy and SBOM. Full exported metric/span cardinality, log/secret/image scanning and attestation remain staged.
- P66: `TenantFairAdmissionTests` and `BlockedDestinationAdmissionTests` show bounded small-fixture progress; not 1/2/4-worker soak or actual performance guarantee. P67 backup/PITR restore gate NOT RUN. P68 actual static graph, known-bad closures and actual writer registration on S01; Intelligence not yet composed; S03 needs real AI DI and zero-write evidence. P69/P70 gateway NOT RUN. Keep all applicable original P/T/BR/F check identifiers.

## Preflight S02: deterministic synthetic-only

[ADR0045](../../adr/0045-multi-entity-execution-contract.md) chooses V2 immutable bundle manifest with exact typed ownership, historical V1 compatibility, new successor validation for changed policy and independent parent commit guard. Use additive EF/embedded SQL 011–014 if still free after checking actual registry. Last implemented 010 immutable approval membership; do not touch/recompute past pins or attempt hashes. If registry has advanced reallocate the next free monotonically ordered IDs before coding; no renumbering applied history. S03 candidate 015–017 are reservations only, later slices allocate on entry.

Conservative first synthetic policy proposal derived from [business rules](../../business-rules.md): learner employee number + conflict-aware name, course code+revision, enrollment learner+course+session date under explicit calendar format; no email/similarity auto-link, no inferred merge, trusted comparable authority versions only, missing/null never clears unless explicitly mapped and independently reviewed, target preferences never overwritten. Unknown source version/ambiguous status/mandatory progress evidence -> Hold. V2 file members must declare entity and format. No live source/target, hard deletes, unproved merge/deactivation or policy guesses. Manual conflict disposition may keep separate, hold or select an already proven current link; unsupported destructive effect remains held. Prior rule policy remains historical; actual organization-specific source authority/timezone/threshold/merge/clear requires explicit approval when introduced.

| Preflight / small fixture | Expected invariant (all NOT RUN) |
| --- | --- |
| Populated 010→011–014 plus fresh schema | V1 rows, pins, old hash, actual attempt/effect approvals and unresolved ownership intact; ambiguous provenance fails closed. App/worker schema readiness refuses wrong revision; roles/RLS and FK verified. |
| Same ID/row number across source member/entity/tenant/namespace | Correct typed identities and link authority, no foreign FK/read, no accidental blocking different kinds; same typed unresolved key cannot dispatch competing plan. |
| Learner/course → enrollment dependency | Both parents proven current, exact target-side parent ref/version precondition plus child precondition at commit or immutable reference proof; if unsupported or parent changed, child not applied, held reason, unrelated branch can progress. |
| Expiry versus changed policy | Unchanged scope renews via existing 010 only, separate explicit Operator resume. Expired after partial writes plus policy change rejects same-scope renewal and creates new validated successor for provably never-sent item (any prior effect/attempt blocks transfer); preserve old Applied/Sending/Unknown ownership/provenance, no duplicate transfer under race, new independent approval, new explicit operator, revoked/foreign/self denied, old rejection veto unchanged. |
| Deterministic manual conflict and reconciliation | Actual target effect count/identity/ref/value and source member/row trace; unequal parent/reference with equal counts fails. Held and transferred rows remain accounted, not silently dropped. EN/VI UI shows reason, evidence and allowed action; mock + real API stack actor journey. |

## Slice sequencing refinement

| Gate | Owner | Required before |
| --- | --- | --- |
| Typed bundle + changed-policy successor + parent commit proof | S02 T01-T07/ADR0045 | Enabling new multi-entity effects, including S08/S10 extensions. |
| Corpus freeze and M1 | S03 T00/T12/ADR0035; 20 draft dev now | Model tuning/promotion; corpus first, language-neutral rules and separated families, actual boundary grading. Replay/no keys CI; live eval budget approval. |
| Mode ownership seam | S03 registry + S07 T01/ADR0044 | Final S03 DTOs; actual Vectigal release/compatibility freeze before S07. No gateway hard dependency. |
| Local retrieval activation and historical facts | S04/05/06/ADR0046 | Real PG18/pgvector trial, pinned exact EN/VI tokenizer/reference proof, measured R0–R4/R5, read-only current auth/citations, independent original budget and history per run/effect. Optional framework/critic/cache off unless measured. |
| Acquisition/consistent snapshot | S08A T01–T04/ADR0047 | External cursor separate from stored-row reader; snapshot loss/reorder/mutation -> no seal/send. Can proceed after S02 if separately authorized. S08B typed child effects after proven source/core. |
| Tiny restore quarantine and privacy/observability | ADR0042/S09-T09 preflight | Before any real external side effect. Restore prior DB while simulator/authority retains receipt, independent egress OFF even stale restored DB, no resend, Unknown owner preserved; do not imply full restore/PITR proof. |
| Full capacity/recovery/release | S09 | 1/2/4 worker measured fairness/queue/interactive p95, bounded pool/slots and actual effect accounting; real full PITR/object manifest target/billing/grants reconciliation RPO/RTO before pilot, Helm/release gates; numeric targets measured/predeclared. |
| Incremental | S10 | Explicit separate GO only proven committed ordering/delete/retention/rebaseline; no reused ADR ID. |

## Execution workflow and resources

- Keep default architecture (modular monolith API/worker, PostgreSQL authority, CAP/RabbitMQ signal, S3-like sealed objects, Angular EN/VI, .NET only). AI never writes/approves; no additional service/Redis/auto healing without justified measured ADR.
- Synthetic fixture first: smallest fail meaningful RED, GREEN, review, same-suite regression. Commands actual Microsoft.Testing.Platform (global.json), deployed API/Dex vs mock browser separate; full hosted CI on approved publication. Never mark case PASS from static inspection or a plan.
- Locally run one bounded task at a time with thermal/RAM/disk guards. Stop/pause safely; no new dispatch under resource guard or stale approval. No 100k rerun for planning or every PR; full 100k release/major-change measurement only. Preserve prior reports/digests and data backups if useful; remove only scoped disposable test volumes/cache after verification and approved cleanup.
- No pipeline credentials/real external targets, no production readiness claim. Publication/commit/push separately authorized; future slices and AI live separately gated.
