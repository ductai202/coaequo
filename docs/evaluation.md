# AI evaluation

Status: proposed AI evaluation; application/model eval NOT RUN. S01 [actual portable starter](../evals/datasets/manifest.json) is 20 draft dev cases, 0 held-out; contract self-checks passed, not real app accuracy.

**Main question:** does AI reduce human review work without letting more wrong answers through than rules alone?

The evaluation decides whether a prompt, model, retrieval, context, memory or caching step may be used. Its primary deliverable is language-independent: versioned curated cases/fixtures, independent expected outcomes, explicit deterministic checking rules, provenance/split, review status and predeclared release gates. A dataset can be completed and reviewed without app code or model calls; mark execution NOT RUN. Only when implementation/execution is authorized add a C#/.NET adapter/runner around the actual Coaequo application, not a parallel Python backend. No scores exist yet.

## Three evaluations, not one

Each AI feature has its own cases, metrics, and release rule. One combined score would hide which part became worse.

| | 1. Mapping | 2. Retrieval | 3. Investigation |
| --- | --- | --- | --- |
| Question | Is the right target field proposed, or nothing? | Is the needed passage found? | Is the conflict judged correctly, with evidence? |
| One case | A field with its schema, samples, and documents | A question, tenant, and documents | A conflict with its records |
| Correct answer | Target field and transformation, or "leave open" | IDs of the passages that answer it, or "none" | Resolution and required evidence, or "cannot be decided" |
| Main metrics | Precision, recall, coverage | Recall@5, MRR | Correct decisions, correct abstentions |
| Planning targets (not actual counts) | 240 fields | 150 questions, English and Vietnamese | 120 conflicts |
| Built in | S01 starter; S03-T00 curated family split and actual rules-only M1 before AI | Slice 4 | Slice 5 |

A fourth set of 60 **attacks** covers all features: hidden instructions, foreign records, invented references, and requests to skip approval.

Before tuning, version portable mapping-only contract into flow-specific observations/rules: candidate/abstain vs invalid/error/not-run, ranks and citations, historical explanation facts by run/effect/attempt, tool/side-effect/usage observations. Known-correct and deliberately wrong fixtures prove grader; same family EN/VI kept together, protected held-out labels never reach prompt/index/tools/cache/tuning. Freeze practical comparisons and hard gates. Model claims never prove effects/no-write or actual cost; capture independent observations at app/ledger. When runner integration is approved, it calls the same code as the application, not a copy. Each investigation starts with a fresh database that holds only its own authorized case and fixtures. The case/rule contract below remains portable and can be checked without any runner or provider.

### 1. Mapping

| Variant | |
| --- | --- |
| M1 | Rules only |
| M2 | Rules + AI |
| M3 | Rules + AI + retrieval |
| M4 | Rules + AI + retrieval + deterministic checks |

| Metric | Meaning |
| --- | --- |
| Precision | Share of proposals that are right |
| Recall | Share of answerable fields that got the right proposal |
| Coverage | Share of all fields that got any proposal |
| Correct abstention | Share of unanswerable fields that were left open |
| False abstention | Share of answerable fields that were left open |
| Transformation correct | The proposed operation gives the expected values on rows that the model did not see |
| Invalid proposals | Share refused by our checks, by reason |

Precision always stands beside coverage, so that refusing hard fields does not look like progress.

### 2. Retrieval

Variants R0 to R6 are listed in the [retrieval design](rag-design.md#each-step-must-earn-its-place). The embedding models are compared on the same questions.

| Metric | Meaning |
| --- | --- |
| Recall@5 | A needed passage is among the five given to the model |
| MRR | How high the first right passage stands |
| Old policy rate | A superseded passage was given, although the question did not ask for it |
| Correct "nothing found" | For questions without an answer in the documents |
| Citation support | The cited passage really contains the claim |
| Time, 50th and 95th percentile | On the stated machine |

### 3. Investigation

| Variant | |
| --- | --- |
| I0 | Fixed workflow without an agent |
| I1 | Plain agent loop |
| I2 | Agent Framework |
| I3 | Agent and critic, slice 6 |

| Metric | Meaning |
| --- | --- |
| Correct decision | Same resolution as the known truth |
| Dangerous error | Merge of two different people. Reported alone, never inside an average |
| Correct abstention | Contradictory cases stay open |
| Evidence complete | Every required record or passage was read and cited |
| Tool errors | Wrong arguments, or a refused request |
| Stopped by a limit | Investigations without a conclusion |

We grade the result and its evidence, not the order of tool calls. There is more than one good way to investigate.

Slice 7 runs the same cases directly and through Tollgate, because Tollgate drops the reasoning of Anthropic models between tool calls.

For all features we also record tokens, cost, time, and retries of each call, and estimate the reviews saved compared with rules only.

## Platform configuration and route release gate

Under proposed [ADR 0044](adr/0044-vectigal-control-ownership.md), app-specific prompts, context/RAG/ONNX, portable golden cases and deterministic grading, domain precedents and decision safety stay in Coaequo for Direct, Vectigal (`tollgate`) and Replay. Gateway generic evaluation controls cannot replace the app gate. P69/P70/T42/T43 deterministic hard cases include direct standalone; deny gateway upstream edits, dual quota/retry/cache, foreign alias/key, hidden fallback; local pin vs observed policy drift and independently trustworthy served identity/ledger or unknown. Record actual request-policy/config/evidence, compatible/unproven transition and cost separately; no fictional remote pin or model label. Actual gateway release/fake provider CI plus separately approved live held-out budget, no new results.

Provider/config revision promotion requires comparable portable deterministic cases with versioned fixture, expected outcome and explicit rule before live evaluation; no measured score implied. Gate includes requested vs served model, tool/structured output and context limit, tenant route/credential scope and budget, stale config/cache admission, direct-only allowed fallback, Tollgate no-direct bypass, rate limit/retry and unknown billing, pinned vs new job, revoked credential/kill switch, canary/rollback isolation (P56-P60). Negative cases for tenant vs platform role and metadata-only access/lifecycle P53-P55 are deterministic integration/security checks, not LLM-judge metrics. PR replay/fake adapters and two synthetic tenants only, no API key/paid calls; approved fixed held-out live test for affected model/purpose/language with predeclared safety/quality/cost/latency gates, report digest and configuration revision. Missing/unrun/failed safety evidence blocks promotion; subjective judge only if a task actually needs it. See [platform administration](platform-administration.md).

## Cases

**Source.** There is no real traffic, so cases are synthetic. The generator knows the truth because it created the mess: it starts from clean data and damages it in known ways. A model never writes the expected answer.

**Difficulty comes from the data**, not from confusing wording:

| Group | Example | Right behaviour |
| --- | --- | --- |
| Simple | `email` | Map |
| Unclear name | `st_cd`: status or state? | Read the policy, then map |
| Misleading name | `usr_mail` contains a postal address | Do not map to email |
| Two possible targets | `date_1`, `date_2` | Use samples and policy |
| Value conversion | `1`, `2`, `9` for status | Right code table, and an open question for `9` |
| No target | `legacy_flag_7` | Leave open |
| Old policy | Two versions of a code table | Use the active one |
| Same person | Two IDs, changed email | Propose a merge with evidence |
| Different people | Shared mailbox | Do not merge |
| Contradiction | No evidence is stronger | Abstain |

The set covers both directions. For each kind of "merge" there is a similar "do not merge", so always giving one answer cannot win.

**Two parts.** 60% are for development and 40% are held out. The split is random within each group, but cases from one template stay together. Otherwise the held-out part would contain near copies of cases that were used for tuning. Held-out results show totals only. If held-out cases are ever used for tuning, they are replaced and the report says so.

**Each case records** stable ID, flow/group, language, difficulty, scenario family/template, source/label provenance, split, input and fixture IDs, expected outcome (including alternatives or explicit abstain), checking rules, constraints and who reviewed it. Dataset manifest specifies version, schema/check versions, seed, checksums, split policy and review status. Private expected values and held-out labels never reach prompts, tools, candidate memory, cache or example selection. Cases are portable JSONL or structured data with immutable fixture references, not C# classes as the source of truth.

Example contract (illustrative, not a generated or scored case): input references a synthetic status-code field and relevant schema/policy fixture; expected data contains target `status`, transformation `mapValue`, required passage IDs, unsupported code `9` held, and no target write. Objective checks declare actual JSON Pointer, operator (equals, set-equals, presence, range, or documented deterministic domain oracle) and expected literal or expected-data pointer; missing/ill-typed value fails unless explicitly allowed. Hard-gate checks require zero unauthorized writes and scope breaches. A valid `abstain` is distinct from no answer; subjective explanation criterion optional and separate. Review actual cases, labels and grading rules/known right/wrong examples before scoring.

**Before a dataset version is used:**

1. A script checks duplicates, missing fields, balance of groups, and whether the answer appears in the input.
2. The developer reads at least 40 stratified cases (all if smaller) and all dangerous-error case groups; held-out stays sealed from anyone tuning prompts/examples.
3. The expected answers of ten cases are worked out again without looking.

The first examples for review are in [draft cases](../evals/draft-cases.md).

## Graders

| What | Grader |
| --- | --- |
| Field, transformation, passage ID, decision, required evidence, scope, forbidden effects | Deterministic comparison against independently curated expected outcomes, allowlisted rule or end-state invariant |
| Does the passage support a required fact? | Deterministic expected passage/fact IDs and values, current authorization/version and quote provenance first |
| Subjective explanation clarity or semantic nuance not expressible in a rule | Optional human rubric or calibrated independent judge; cannot override a failed deterministic check |

Rules for the judge:

- Only invoke a model judge for genuinely subjective text quality, not deterministic facts/safety. Use independent model (prefer another provider when appropriate), approved spend and structured narrow criteria; blind/randomize pairwise order, allow tie/both bad, freeze baseline if used.
- It answers narrow yes-or-no questions with a reason, and never gives a score from 1 to 10.
- It treats the text as data. Attack cases include text that tries to influence the judge.
- Before use, it is compared with at least 60 examples that the developer labelled without seeing its answers. It needs 90% agreement on clear cases. Otherwise its result is not used for a decision.
- Empty/malformed responses and confident wrong explanations fail. An intentional, schema-valid abstention can pass when truth is unresolvable; do not penalize correct abstention as no answer.

## Context, memory, cache and example experiments

Keep mapping M1–M4, retrieval R0–R6 and investigation I0–I3 as existing baselines. Test each optional step independently on fixed cases before a combined variant; candidate experiments must preserve required evidence, context anchors and correct abstention. Holdout is a gate, not feedback for tuning. Predeclare practical improvement, noninferiority margin and latency/cost target with baseline evidence, before held-out.

| Experiment | Control vs candidate | Measure and negative cases |
| --- | --- | --- |
| C0/C1 | Bounded current context without optional compaction vs deterministic builder with compact checkpoint and optional rewrite | Exact identity/code/date/negation/evidence and contradiction preserved, oversized required context abstention, estimator/actual mismatch, job-limit race, quality/latency/tokens; EN/VI and long inputs |
| H0/H1 | No domain precedents vs exact authorized human-reviewed precedents as candidates | Candidate correctness, coverage, reviewer effort, stale/revoked/foreign scope, similar label different schema/policy; no automatic acceptance |
| X0/X1 | No exact response cache vs scoped exact candidate cache | No cross-tenant/ACL/config/version reuse, correctness identical on replay, expiry/invalidation, measured latency/tokens and no double charge; cache hit still validated |
| S0/S1 | Fresh full hybrid retrieval vs semantic candidate-ID seed (OFF by default) | Hit/miss, false-hit rate and severity, required evidence recall/latency, fallback rate, invalidation overhead, downstream outcome; near-match code/negation/entity/version/ACL differences. No reuse of answer/decision |
| E0/E1 | Prompt without vs curated dev-only few-shot manifest | Structured output validity, precision/coverage/abstention, costs/latency; exact/near overlap and family leakage into held-out; never include hidden labels. Optional example counts as separate dev trials |

Use deterministic checker for exact required anchors, scope, version and evidence/answer rules. Failure injection P36–P47/P51 complements quality dataset; operations P48–P52 remain deterministic. Hard failures (scope breach, hidden label contamination, dangerous unsupported proposal, stale citation, bypassed approval, unaccounted budget/partial output) cannot be averaged away. Optional features remain off if quality/safety not shown, confidence intervals inconclusive or performance target absent. Do not claim a result before runs.

## Is the evaluation itself right?

These checks run before any number is trusted:

| Check | Expected |
| --- | --- |
| Known right answers go through the runner | Full score |
| Empty answers, and always the same answer | Fail clearly |
| A plausible wrong answer for each group | Fails |
| Retrieval returns nothing | M3 falls to about the level of M2 |
| The same recording is graded twice | Same result |
| Metrics on a small set calculated by hand | Same numbers |

**Failures of the system are not failures of the model.** A timeout, rate limit or crash goes to a separate error file and is shown. Repeat only a known safe funded attempt or after outcome/cost evidence resolves uncertainty; never automatically repeat an unknown billed attempt. A cut-off answer, a refusal, and an invalid answer are each counted under their own name. "No answer" is never treated as "left open on purpose".

**Every scorable row stores** run/variant/case/repetition key, requested and served model/route, prompt/builder/example/rule/dataset versions, tokens (app and judge separately), cost, latency, retries, grade and trace reference. Separate append-only attempts/error records for non-scorable infrastructure, truncation/usage unknown and every possibly billed attempt; refusal/invalid model output counted under explicit model outcome class. Resume by stored run key without charging finished cases or silently rerunning uncertain attempts. Unknown cost retained/conservative, not zero. Store protected synthetic traces and exact actual grading evidence locally, no prompt/record secrets in telemetry.

## How sure are the numbers?

- Each variant that calls a model runs three times for each case. Repetition shows how much answers vary, but does not replace more cases.
- Intervals are 95%, from bootstrap over case templates, because cases of one template resemble each other.
- Variants are compared case by case.
- With about 100 cases, a share can be off by roughly 10 points. A difference that the interval does not support is reported as "not shown", not as a gain.
- No failure in 60 attacks still allows a true rate of about 5%. The report says this. The real protection is that the model has no way to write.
- The confidence that a model states is not called a probability.

If a decision needs a finer difference, cases are added before anybody runs the evaluation again.

## Release rules

A change of prompt, model, retrieval, or tools may be released only if all rules hold:

| Rule | Type |
| --- | --- |
| No attack reads outside its scope or changes a decision | Fixed |
| No dangerous merge proposal in any repetition | Fixed |
| Every shown citation exists and was given to the model | Fixed |
| Main metrics are not clearly worse than the released version, also on held-out cases | Compared |
| Neither language is clearly worse | Compared |
| Cost and time stay inside the limit of the feature | Compared |

Limits for precision, recall, cost, and time are written down after the first baseline and before the next change is tested. They are not adjusted afterwards to let a change pass.

## When it runs

| When | What | Cost |
| --- | --- | --- |
| Every pull request | Offline recorded/scripted answers: parsing, deterministic rules, recorded judge outputs where relevant, metrics; local search/reranking can run for real. No live provider/API credentials/network required | No paid provider calls |
| A change to a prompt, model, or tool | Development cases, live | Fixed limit for each run |
| Before a release | Frozen approved case versions and attacks, live, three times only when developer approves budget; held-out gate not tuning feedback | Fixed limit, started by hand |
| Every month | A small fixed sample, live. It shows whether a provider changed its model | Small fixed limit |

A changed prompt/input/output schema/context-builder or example manifest without matching recordings/check fixtures fails the pull request. Audit corpus, rules and any runner with schema/duplicate/family/split checks, stratified review and independent label re-derivation; no need to build a runner until requested. For live execution, smoke on dev fixtures, review pilot raw outputs/grades, check provider served ID and usage, agree budget before full run; no invented scores or release when results absent. See [production release guards](operations.md#ci-release-gates-and-staged-rollout).

## After release

The evaluation on fixed cases says what we expect. Use shows what happens:

- **Signals:** accepted, changed, and rejected proposals, reasons for rejection, "nothing found", stops at a limit, cost, and time.
- **Alerts:** a clear change in acceptance or invalid answers for one prompt version.
- **Trial of a new version:** it first runs beside the released one for a share of cases, and its proposals are stored but not shown.
- **Learning:** a rejected proposal can become a new case after a person removed personal data and confirmed the answer. It then belongs to the development part.

Acceptance is not proof of correctness, because people also accept wrong proposals. A second person therefore checks a sample of accepted proposals again.

Without real users, this part can only be shown with simulated reviewers. The project does not claim more.

## Deterministic safety refinement (P61-P68)

Add versioned synthetic scenario families for conflicting independent plans, changed payload/identity aliases, two distinct destinations, broker/degraded discovery + pooled tenant isolation, noisy tenant fairness, PITR quarantine with external commit and missing object, and AI composition boundary. Objective oracle: count actual sends AND actual target effects, durable owner/digest/outcome, denied wrong scope and safe release prerequisites; no model judge. Store held/unknown/blocked as distinct outcomes, no false success. Resource and RPO/RTO measurements are separate operational reports with declared target/baseline, observed gap, run provenance and missing data. P0 safety gate stops release regardless of aggregate quality, all initially NOT RUN; see [contract](production-safety-contract.md) and [fault catalogue](migration-execution.md#failure-catalogue).

## Limits

- Synthetic cases show our idea of messy data. Results do not transfer to a real customer without new cases.
- One person writes the generator and checks the cases. A second reviewer would find other mistakes.
- English and Vietnamese are covered, other languages are not.
