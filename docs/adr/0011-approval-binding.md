# 0011: An approval covers exact content

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

If someone approves a plan and the plan then changes, the approval says nothing about what will run.

## Decision

- Compute one hash over the snapshot, mapping version, policy version, items, and thresholds.
- The approval stores this hash and an expiry time.
- Check hash, expiry, policy, and the approver's role at start and before each batch.
- One database constraint allows one decision for each request.
- Expired approval on a settled, partially executed Paused plan may be superseded only for unchanged exact pins and remaining Pending membership, with current roles, new independent review, conditional versioned transactions and append-only audit. Do not refresh the old expiry or replace an unexpired request. Renewal itself never resumes dispatch. Explicit denial is a veto on the unchanged plan, not an opportunity to seek another approver.
- Bind each historical write/attempt to the approval under which it was actually admitted. Approval supersession must not rewrite old traces, effects, counts, or decisions. Persist the remaining-scope receipt; explicit operator resume uses the new approval and fresh plan version.

## Advantages

- Changing anything after approval stops the run without anybody noticing first.
- The audit log can prove what was approved.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Approve a plan by ID | Simple | The content behind the ID can change |
| Freeze the plan after the request | No hash needed | Policies and source data still change outside the plan |
| Sign each approval cryptographically | Protects against a database administrator | That risk is accepted in the threat model |

Costs that we accept:

- A harmless change also needs a new approval.
- The order of fields in the hash must stay stable between versions.

## How we check it

Failure tests P12, P13, and P16; additionally prove expiry after a partial write, sealed-scope renewal, independent decision, explicit resume, no duplicate writes, original versus renewed trace provenance, denial veto, and concurrent/stale/foreign/expired request and decision guards. Evidence is recorded separately in the Slice 1 verification runbook.

## Reconsider when

People approve the same unchanged work again and again.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
The S01 immutable manifest binds exact snapshot/map/version/policy/physical target contract and item payload digest, with canonical hash persisted in the request. Database constraints and current independent actor check tie admission to the approved scope. Plan-ID approval has weak provenance; frozen plan rows without a digest do not cover external policy/target/grant drift; digitally signed approvals can add tamper evidence against privileged database administration but key management and attestations are a different threat/cost decision. Retain digest and append-only receipts; do not promise cryptographic nonrepudiation against a privileged attacker.

**Costs and failure limits.** Local current checks cannot prevent a late external commit after the last authorized check. Expiry refresh must never rewrite an earlier decision; 010 immutable remaining membership and attempt/effect approval pins make historical and renewed authority distinct. A rejected renewal is a veto on unchanged work. Policy change, changed target contract, mapping/schema/graph or source pins are not expiry: [ADR 0045](0045-multi-entity-execution-contract.md) requires a distinct successor only for provably never-sent items, preserving Applied/Sending/Unknown/prior effect history. V2 logical dependency references belong to the approved canonical manifest; materialized exact wire intent remains separate immutable effect proof, not a post-approval item edit. Use V1 expiry contract untouched and keep V2 admission fenced until 014.

**Evidence and gate.** [S01](../runbooks/slice1-verification.md) records 009→010 populated upgrade preservation, independent renewal of 34,585 pending while 62,369 already applied, self-approval denial, no send before explicit operator resume, 96,954 applied/matched total and 3,046 held. The original terminal trace assertion wrongly expected the current approval on historical items; separate read-only follow-up compared 60 independent fields, effect/attempt/membership and exact old/new approval split. Acceptance is combined execution + follow-up, not one green runner. [S02 T01–03](../runbooks/slice2-verification.md) keeps V2 Draft-only and validates policy/conflict foundation; typed validation, graph hash, high-risk review, immutable successor and dispatch still pending. Before enabling V2 sends test one-winner CAS, stale/foreign/expired/self or revoked actors, same prior rejection, policy change before/after send gate, prior-effect Pending exclusion, zero historical replay, exact transfer counts, and real target sends/effects. Reconsider expiry duration or batch scope on measured review interruption/operational burden; explicit owner approval needed to alter safety conditions.
