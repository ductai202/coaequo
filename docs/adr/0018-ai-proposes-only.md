# 0018: AI proposes, and a person accepts

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 3

## Context

Automatic acceptance would save the most work. A wrong mapping changes thousands of records at once.

## Decision

- No AI result is accepted automatically, whatever its confidence.
- Deterministic checks run first. A person only sees proposals that passed.
- Show confidence as the estimate of the model, never as a probability.
- A person can reject any proposal, and can finish everything without AI.

## Advantages

- One wrong answer costs a review, not a data repair.
- A model that was manipulated by a document still cannot change data.
- Accepted and rejected proposals become evaluation data.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Accept above a confidence threshold | Much less review | The numbers of a model are not calibrated. A threshold would only look exact |
| Accept low-risk fields automatically | Less review where mistakes are cheap | Needs evidence that does not exist yet. It is the first candidate for later |
| Ask for approval of each record | Most careful | Nobody reviews 100,000 records with care |

Costs that we accept:

- Saved work is limited to finding and explaining. People still decide.
- People can get used to clicking accept. The interface shows evidence and failed checks first.

## How we check it

An architecture test and an API test: no path leads from a proposal to a published mapping without a user.

## Reconsider when

A calibration study on real decisions supports a limited exception.

## Retrospective review (2026-12-31; explanatory, not a new decision)

Review the proposed rule/mapping or conflict disposition with evidence and impact, not thousands of individual rows with rubber-stamped decisions. A model estimate cannot replace deterministic checks or accountable approval. Automatic acceptance reduces clicks but puts every governed record at risk from one wrong rule.

Require capability and behavioral denial proofs ([0043](0043-module-boundary-proof.md)): known-bad/static/actual composition, malformed or tool-injected proposal, foreign/stale evidence, revoked reviewer, stale mapping version and no publish role. AI unavailable leaves manual workflow. Candidate acceptance is neither plan approval nor target dispatch. Human decisions reused as precedents are separately promoted/scoped per [0033](0033-domain-memory.md), not automatically published as customer eval data; [0035](0035-portable-evaluation.md) separates dev examples and holdout.

**Observed:** [S01](../runbooks/slice1-verification.md) verifies deterministic role-separated mapping, approval and execution; [S02 T03](../runbooks/slice2-verification.md) verifies immutable scoped manual conflict disposition and forged-evidence denial, zero effects/approval from conflict. Neither is a live AI boundary/attack test; S03 NOT RUN. Low-risk automatic acceptance is not approved; only reopen as a distinct ADR with calibrated holdout, bounded affected scope, rollback and independent safety review.
