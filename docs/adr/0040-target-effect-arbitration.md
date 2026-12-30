# 0040: Arbitrate target effects across independent plans

- Status: Proposed refinement; owner approved review correction, detailed plan awaiting implementation authorization.
- Date: 2026-12-30
- Needed in: slices 1, 2, 8, 10.

## Context and decision
ADR 0006/0036 handles retries of one item, but overlapping independently approved plans can create distinct intents for the same destination identity. Adopt [production safety contract section 1](../production-safety-contract.md#1-one-namespace-and-one-unresolved-business-effect): PostgreSQL unique target-scoped identity row, durable active/unknown owner, exact payload digest, separate logical effect/attempt key, proof-only release. Scope links and approval to validated target connection/identity namespace; reject ambiguous aliases. Target atomic condition/fencing complements, not substitutes blindly for, local ownership.

## Alternatives and trade-offs
Per-plan locks miss overlap; target key alone can expire or differ across intents; serializing every plan per tenant overblocks unrelated rows. Identity-row arbitration adds lock/index cost and held states, but allows independent targets/entities to proceed. Non-idempotent targets lacking proofs remain parked.

## Tests and reconsideration
P61-P63/T36-T37: competing plans, late commit, different payload/key, changed target and proven release. Measure lock contention before partitioning; rely on verified destination atomic guarantees only with adapter contract and tests. No global exactly-once claim.
