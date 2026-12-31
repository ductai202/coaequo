# 0032: Deterministic context and three budget boundaries

- Status: Proposed
- Date: 2026-12-30
- Needed in: slice 3, extended in 4 and 5

## Context

Large schema, policy and multi-step tool results can exceed a model window, discard a contradiction or spend the same budget twice. ADRs 0015 and 0023 set the model pipeline and checkpoint baseline.

## Decision

Use a versioned C# context builder for all model requests; authoritative mandatory anchors first, bounded evidence/artifacts and deterministic packing, explicit abstention on overflow. Keep request window/output reserve, aggregate job/investigation limits and tenant currency/concurrency separate. Provider/model accurate tokenizer contract when supported, conservative measured estimator otherwise. Reserve atomically before each attempt; settle actual usage once; keep unknown cost reserved/conservative, never auto-repeat partial/unknown response. Persist structured checkpoint/observations/IDs and enforce original limits after resume; no unconstrained model-written conversation memory. See [context design](../context-engineering.md#1-deterministic-context-builder-slice-3-extended-in-4-and-5).

## Advantages

- Scope, provenance, context coverage and billing are testable independently of model.
- Tool output and fallbacks cannot expand data access or reset limits.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Send full history | Simple | Overflow, stale evidence, cost and privacy |
| Model-written summary only | Compact | May change exact numbers/identities/negations |
| Global token/cost limit only | Fewer counters | Cannot stop single oversize request or prolonged investigation |
| Provider budget alone | Less code | Does not enforce Coaequo job/tool limits or direct route |

Costs that we accept: packing, tokenizer calibration, reservations, and sometimes abstaining instead of attempting.

## How we check it

P36–P39, P45–P47, P20 and P27; synthetic EN/VI and near-window tests, concurrent requests, interrupted attempts, exact anchor preservation, no lost contradiction and no partial accepted output.

## Reconsider when

Measured required context cannot fit with safe decomposition or provider counters become reliable enough to lower margins; no permission or review weakening.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** Full history maximizes available context but overflows and carries stale/private evidence; sliding windows cheaply truncate but can lose a mandatory ID or contradiction; model summarization compresses but cannot authoritatively preserve exact numbers/negations. Provider counters help settlement, not admission. Deterministic anchor-first packing, window/output reserve, job and tenant budgets achieve bounded authorized evidence at the cost of calibration, reservations and possible abstention; route-specific monetary ownership remains ADR0044.

**Failure modes and proof.** Huge tool response, EN/VI and conflicting near-window inputs must preserve mandatory anchors or abstain before send. Parallel workers, counter error, crash after possible send and resume must enforce original limits with atomic reservation; unknown is retained, overrun visible and affected dispatch paused. Compare measured exact/estimated counts, packing latency, coverage and abstention by frozen input family, not guessed margins. **Observed:** Slice 1 proves deterministic migration and historical approval continuity, not AI context/token budgets; S03-S05/P36-P39/P45-P47 parity and usage tests remain proposed. **Revisit:** Better tokenizer support or failed safe decomposition justifies reviewed calibration/decomposition, never permission weakening. Exact tokenizer/margins pending measurement.
