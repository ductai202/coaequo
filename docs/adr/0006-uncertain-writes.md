# 0006: Record the intention first, then resolve what is uncertain

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

A worker can die after the target accepted a write and before we stored that. From our side this looks the same as never having sent it.

## Decision

- Save each item as `Sending` before calling the target, and never hold a transaction during the call.
- Compute the idempotency key once, with the plan, and store it.
- If the target honours the key, send again with the same key. If not, look the record up by its source ID, wait, look again, and only then retry.
- What cannot be proven stays `Unknown` and is shown to a person.

## Advantages

- No write is ever forgotten, because the intention was saved first.
- The guarantee is stated per target instead of promised in general.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Retry and hope | Simple | Creates duplicates on targets without idempotency |
| Mark as failed and stop | Never duplicates | Many records that were written would be reported as failed |
| Distributed transaction | Real atomicity | Web APIs do not take part in one |

Costs that we accept:

- One extra commit for each batch.
- Without idempotency support, a very late request can still create a duplicate. It is detected afterwards, not prevented.

## How we check it

Failure tests P5, P6, P8, and P9, against both modes of the simulator.

## Reconsider when

A real target offers a better way to query an outcome.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
The original retry wording is superseded in the owner-approved safety refinement [ADR 0040](0040-target-effect-arbitration.md), [ADR 0036](0036-uncertain-outcome-refinement.md) and [ADR 0045](0045-multi-entity-execution-contract.md). A lookup that appears empty, even after waiting, is **not** proof that an earlier request cannot still commit. A local epoch cannot fence the remote API. The actual S01 sender creates one durable effect/key and exact payload digest at intent admission under the canonical destination identity owner; a separate attempt number/lease identifies each dispatch. No DB transaction spans network I/O. A strict verified adapter may replay only that identical persisted effect/key/digest within the proven retention and eligibility window; inconclusive weak outcomes stay parked/Unknown. Do not treat refused replay as proof that a previous send did not commit, and never release an unresolved owner to an independent plan or remapped source key. A verified consumed atomic precondition/exact receipt or authoritative no-pending-commit plus remote fencing is needed for release.

**Alternatives and cost.** No automatic retry is safe but leaves committed-but-unacknowledged rows for manual reconciliation; strict exact replay can recover without duplication only under the verified contract; global per-tenant serialization blocks unrelated work yet still cannot fence a late remote sender. Durable per-identity ownership plus proof costs ledger writes, index contention, and explicit held cases. This is not exactly-once delivery or universally exactly-once remote effects.

**Evidence and gate.** [S01 verification](../runbooks/slice1-verification.md) records real disposable PG/HTTP cross-plan unknown, late commit, strict replay, weak inconclusive hold and refusal-of-replay cases; the 100k synthetic execution/accounting and independent read-only trace follow-up showed 96,954 matched/3,046 held and no Unknown or unexpected target duplicates. That run does not establish the same guarantee on a real LMS. T01 simulator courses/enrollments prove synthetic atomic parent/own precondition and historical strict receipt; S02 actual V2 application dispatch, logical approval versus fixed materialized wire intent, key domain separation, parent race and successor recovery remain gated by 014/T04–06 ([S02 record](../runbooks/slice2-verification.md)). Reconsider adapter-specific outcome resolution only after measuring its documented idempotency retention, identity scope, remote preconditions and ability to prove no late commit; test actual sends/effects under timeout, zombie lease, expired key, conflict, exact replay and independent plans. If proof is unavailable, hold rather than weaken safety.
