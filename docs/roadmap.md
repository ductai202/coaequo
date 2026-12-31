# Roadmap

Status: Phase 1.4 (21 screens) and Phase 1.5 (ten-slice planning baseline) completed 2026-12-30. S01 synthetic acceptance and hosted CI verified through main `eef8d27`; [actual evidence](runbooks/slice1-verification.md). Owner approved post-S01 review direction 2026-12-31. S02 T01–T04 passed bounded local synthetic validation gates ([evidence](runbooks/slice2-verification.md)); T05–T09 are pending, V2 approval/dispatch disabled. S03–S10 tests remain NOT RUN until observed; no production readiness or AI quality claim.

Work proceeds in vertical slices. Each one ends with something that runs, is tested, and can be shown. The durable core comes first, because AI suggestions are worth little if the system cannot write them safely, and because AI needs a baseline to be compared with.

| Slice | Outcome | AI in it |
| --- | --- | --- |
| 1 | Learners migrate from CSV, surviving a killed worker; minimal metadata-only platform directory | None: rule-only baseline |
| 2 | Courses and enrollments, conflicts, full approval rules | None |
| 3 | AI mapping suggestions and direct/replay provider registry + scoped routing controls | Structured output, deterministic context/window, attempt budgets/fallback, exact candidate cache, curated dev-only examples and portable evaluation |
| 4 | Policy knowledge | Existing advanced RAG: hybrid search, reranking, corrective step, citations; reviewed domain precedent candidates; optional semantic retrieval seed experiment OFF |
| 5 | Conflict investigator | Bounded tools/artifacts, structured context checkpoint, streaming, durable resume with original budget |
| 6 | Historical reconciliation facts and optional scoped MCP | Read-only explanation, objective checks, optional judge/critic |
| 7 | Vectigal integration (formerly Tollgate AI; `tollgate` route) and explicit tenant gateway binding | Scoped application keys, delegated gateway budgets, trustworthy observed policy/usage and traces |
| 8 | 08A source acquisition/immutable snapshot; 08B progress, certificates and reference-safe writes | None required; 08A can advance after S02 with separate GO |
| 9 | Kubernetes, platform fleet health/dashboard, runbooks, SBOM/release verification, scale tests, final demo | Load test with AI separate, scoped shadow/canary/kill switch/rollback |
| 10 | Optional incremental sync | |

Telemetry, tests, documentation, and CI are part of every slice. Slice 9 deepens them; it does not introduce them. Reconcile each slice with the actual predecessor outputs and scope. Bring forward only the S07 contract/ownership seam before S03 DTOs, a tiny restore-quarantine rehearsal before any real external effect, and bounded fairness/telemetry observation before scaling. Full gateway integration, RPO/RTO/PITR, Helm/soak and real-pilot gates stay in their assigned slices. Proposed ADRs and measured parameters retain their gates. Context/memory/cache/examples not prerequisites for durable slices 1–2. Optional techniques off unless gated. Dataset-only eval delivers portable cases/expected outcomes/rules, not a mandatory runner or paid calls.

### Architecture review corrections

Owner approved P0/P1 design corrections on 2026-12-30, not application implementation. [Production safety contract](production-safety-contract.md) and proposed ADR 0040-0043 plus P61-P68/T36-T41: S01 cross-independent-plan arbitration, destination namespace, scoped discovery/degraded broker, baseline fair admission and module proof; S02/08/10 extend identity and uncertainty proof; S03 actual AI composition/AI-off; S09 measured fairness/resource limits and backup/PITR restore quarantine with RPO/RTO drill before any pilot with real data. Keep single modular monolith and approved 21 screens. No prod-ready claim before verified gates.

### Post-Slice 1 review direction (2026-12-31)

- S02: additive schema after 010, typed identity and immutable multi-snapshot manifest, one link authority, policy-change successor revalidation versus expiry renewal, parent commit-time proof or Hold. [ADR 0045](adr/0045-multi-entity-execution-contract.md).
- S03: 20 draft dev cases/0 held-out (not the 240-field planning target); freeze family-level corpus and measure rule-only M1 at real app boundary; live AI only separately approved.
- S04-S06: actual PG18/pgvector trial, tokenizer/reference parity before large model use, activation safety, optional investigator/critic; pin explanations to exact historical run/effect. [ADR 0046](adr/0046-retrieval-activation-and-immutable-facts.md).
- S07: close three-mode contract in S03, pin actual gateway capabilities before later integration. S08: acquisition separate from stored reader; 08A first proven connector, 08B entity expansion. [ADR 0047](adr/0047-source-acquisition-boundary.md).
- Keep hosted PR safety gates and small fixtures; full 100k target benchmark release-tier, not required again to start S02. S09 full restore and 1/2/4-worker capacity trial; S10 optional OFF unless proven and authorized.

## Slice 1: the smallest end-to-end path

**Scope:** one entity (learner), one source (CSV), one target (simulator), and two seeded tenants with roles. Conflicting records are held and reported; resolving them comes in slice 2.

Order of work:

1. Solution, local Docker environment, CI, migrations, development sign-in.
2. Seeded data generator and target simulator with fault injection.
3. Streaming CSV import with resume, then profiling.
4. Transformation DSL and rule-based mapping.
5. Plan creation, validation, and approval.
6. Batch execution with leases, retries, and uncertain outcomes.
7. Reconciliation.
8. Screens: sign-in, datasets, mapping, plan, approval, run progress, reconciliation; minimal Platform Console metadata directory, job status and scoped/audited lifecycle controls (screen 20). No raw content or impersonation.

Each of steps 3 to 7 includes its screen. Step 8 completes language, empty, and error states.

**Historical acceptance criteria:** individual criteria below are not asserted PASS merely because the synthetic handoff passed. See [evidence and remaining gates](superpowers/plans/00-post-slice1-gates.md).

- [ ] A 100,000-row CSV goes from import to reconciliation, with memory measured and bounded.
- [ ] Tests P1 to P15 from the [failure catalogue](migration-execution.md#failure-catalogue) pass.
- [ ] Killing the worker during a run, then restarting it, leaves no missing or duplicate records on the idempotent target.
- [ ] On non-idempotent target, lost reply/empty lookup and zombie resuming after Sending plus lease expiry do not authorize blind replay: authoritative absence plus no old dispatcher/in-flight commit or Unknown parked (P7/P48). Test target fence where supported; local epoch does not fence remote send. Forced late duplicate reported, not fixed silently. Equal counts with different identity/field/reference fail reconciliation (P49).
- [ ] Nobody can execute a plan that is unapproved, stale, or approved by its requester.
- [ ] Any target field can be traced to its source, mapping version, and approval.
- [ ] Portable independent case/expected/rule contract and known good/wrong fixtures reviewed; rule-only mapping baseline measured once implementation/execution authorized.
- [ ] Privacy, deterministic CI and dependency scan/SBOM starting gate checked (P51/P52); actual results only.
- [ ] Two seeded tenants/platform grant, tenant role cannot reach platform endpoints, platform role cannot read raw data/approve/write, scoped suspend/park retains unknown state, no self-grant and audit/concurrency/deny tests (P53-P55). See [platform administration](platform-administration.md).

## Later slices: acceptance

**Slice 2.** LMS exports are imported as files, so TMS and LMS data can be compared before REST connector exists. Load order and blocked children work. Conflict cases open for BR-01 to BR-04 and field-ownership disputes. P16, P17 and P49 pass. Continue deterministic core only; AI precedents not required. Prove additive upgrade from populated schema 010, typed bundle source/identity, distinct policy reapproval, parent commit-time contract and actual historical effect/trace before enabling new writes.

**Slice 3.** After approved slice detail: model only for ambiguous fields, deterministic C# context and structured output, typed abstention, job/tenant atomic attempt reservation, exact candidate cache revalidation direct only, optional reviewed dev-only examples. OpenAI, Anthropic and replay same app boundary; rule-only works with AI off. P18–P21, P35–P38, P42, P44–P46, P50–P52 pass (P20/P37 no new reservations above job/tenant cap; P38 actual remote usage can overrun, recorded and calls paused). [Eval self-checks](evaluation.md#is-the-evaluation-itself-right) before scores; offline PR replay no keys/paid calls, live dev/held-out only after budget approval. Compare M1/M2, C0/C1, X0/X1 and E0/E1 as relevant, no invented gain; optional switch off if unsafe/inconclusive. Platform AI Provider Control (screen 21): direct/replay registry, write-only credential refs, immutable scoped policy revisions, tenant choices within allowlist, pinned job/attempt config, replay + approved evaluation gate, scoped canary and compatible rollback/kill switch, P56-P58/P60.

**Slice 4.** Citation opens exact active authorized passage; local embeddings in .NET match reference vectors; original R0–R6 advanced RAG in EN/VI. Context-preserving corrective rewrite once. Human-reviewed scoped precedent candidate lookup, promotion/expiry/revocation. Semantic cache optional candidate-ID seed OFF until benchmark: exact scope/anchors, fresh evidence/rerank or full search. Compare H0/H1, S0/S1 independently, no need to enable if unsafe or no measured gain. P22–P25, P39–P41, P43 pass.

**Slice 5.** Each investigation within cumulative tool/attempt/token/time/cost limits; bounded masked tool result/artifact ref; durable structured checkpoint and complete human-reviewed output. Scope rechecked on resume/use; no blind repeat of uncertain billed attempt. Stream provisional steps, incomplete labelled, manual fallback. P25–P27, P37–P41, P47, P51 pass. Compare I0–I2, M1–M4, precedent/compaction as relevant.

**Slice 6.** External MCP client uses read-only scoped tools, cannot reach foreign tenant or write/promotion/approval. Multi-agent experiment vs single-agent baseline reported whichever way it turns out; calibrated subjective judge only if needed, cannot override safety.

**Slice 7.** Both systems run together in CI with synthetic tenants/two test keys and replay/fake model, trace proposal to gateway call and known vs unknown cost. Tollgate owns tenant spend, Coaequo request/job cap remains; no direct fallback/local response cache. Core works without gateway. P31–P34, P38, P45–P47 pass; live direct vs Tollgate comparison only approved/budgeted. Extend provider screen with explicit per-tenant alias/binding and local caps, not upstream gateway edits; direct retains upstream controls, Vectigal sole gateway authority. P58-P60 route revoke/outage and no hidden direct fallback; P69/P70/T42/T43 prove no dual control/retry/quota/cache, local pins versus observed gateway policy/actual identity, incompatible drift pauses/abstains. See proposed [ADR 0044](adr/0044-vectigal-control-ownership.md).

**Slice 8.** The PostgreSQL and REST connectors resume after interruption. P28 and P29 pass.

**Slice 9.** Helm install/upgrade/rollback, scoped shadow and synthetic canary, kill switch and approved rollback; alert runbooks/SBOM/dep/secret scan gate. P30 and P50–P52 pass. Benchmarks at 10,000 and 100,000 records, 1,000,000 if hardware permits, state environment and limitations. Demonstrate P6/P8/P9/P48/P49, no blind replay/hidden loss. Runbooks exercised, 3–5 minute demo scripted; no real traffic claim. Extend Platform Console with measured fleet health, scoped metadata audit, incident handoff and P55/P56/P60 rollback/kill isolation. No global content explorer.

## Risks

| Risk | Response |
| --- | --- |
| Too large for one person | Every slice is demonstrable alone; slice 10 is optional |
| Infrastructure crowds out AI | Slices 1 and 2 have fixed scope; new ideas go to later slices |
| AI features added for show | Each needs a job and a measured comparison |
| Golden dataset too easy or tuned against | Held-out set; hard and unresolvable groups reported separately |
| AI libraries change quickly | Used behind module interfaces, with pinned versions |
| Provider cost | Recorded responses in CI, and a spending limit for each live run |
| Tollgate changes its contract | Tests pin a released version; slice 7 starts by reading the current contract |
| UI takes too long | Only the screens a slice needs |

## Decisions needed

| Decision | Needed before |
| --- | --- |
| Approve this architecture and slice 1 scope | Any application code |
| Spending limit, purpose output reserve, model/token counter calibration, agreed noninferiority/release limits | Slice 3 live or feature enablement |
| Precedent promotion policy, freshness and retention | Slice 4 |
| Semantic candidate-cache threshold/TTL and measured benefit | Optional experiment slice 4, default OFF |
| Context artifact retention, checkpoint retry and unknown cost resolution | Slice 5 |
| Operational alert thresholds and canary/rollback stop condition from baseline | Slice 9 (measure from slice 1) |
| Public website | After slice 9, as separate work |
| Platform grant provisioning and permitted lifecycle actions; metadata retention and emergency disable authority | Slice 1 platform scope |
| Direct provider/model allowlist and secret store, local purpose caps and scoped route rollout; Vectigal authorized aliases/application-key refs only, no upstream dual admin; observed gateway compatibility and cost evidence | Slice 3 provider control; 7 gateway delegation; 9 regression P69/P70 |
| Repository license | First public announcement |
