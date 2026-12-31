# 0042: Restore external-effect safety before reopening

- Status: Proposed refinement; owner approved review correction, detailed plan awaiting implementation authorization.
- Date: 2026-12-30
- Needed in: slice 9 before any real pilot.

## Context and decision
Restoring a DB/image does not rewind remote LMS writes or provider billing. Require tested PG backup/PITR and object manifest verification, recovery quarantine independent of restored state, reconcile external effects, unknown spend and current revocations before reviewed scoped release. See [contract section 3](../production-safety-contract.md#3-recovery-quarantine-s09-before-pilot-or-real-data). Set explicit RPO/RTO objectives and measure actual.

## Alternatives and trade-offs
Image rollback alone cannot recover data or external effects; restoring and auto-resuming is unsafe; enterprise active-active infrastructure is not justified in a portfolio. A disposable restore exercise demonstrates procedure and failure semantics without claiming HA. Unknown scope stays quarantined.

## Tests and reconsideration
P67/T40: PITR before late external commit, missing object, revoked grant/credential, uncertain usage, no outbound until evidence and independent release. Reconsider HA/backup provider and retention when target workload/SLA/compliance requires it; do not market synthetic drill as production SLA.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** Image rollback cannot rewind DB or independent external effects. Restore + automatic resume gives apparent lower RTO but may duplicate a write, resurrect revoked access and erase outstanding bills. Active-active might improve availability but increases distributed consistency and operating cost; does not eliminate external uncertainty. External restore quarantine and current target/provider reconciliation accept slower partial recovery in exchange for correctness; only reviewed proven scope opens.

**Failure modes and proof.** Restore DB before independently retained target receipt, missing/hash-mismatched object, revoked current role/key, prior dispatcher still alive or stale restored flag: external egress remains isolated for old AND restored senders regardless of DB; no new sends, retain unknown ownership/cost and deny stale grant. Local lease is not remote fence. **Observed:** [verification](../runbooks/slice1-verification.md) binary PG archives with listing/hash and actual 009→010 upgrade preserved 72,076 preexisting effects/attempts; not a restore/PITR/RPO/RTO/HA test. Proposed 3–8 item early S09-T09 synthetic quarantine rehearsal before any real target mutation/paid live AI; full isolated PG+object restore with measured RPO/RTO at S09 before pilot. **Revisit:** Backup/retention/encryption/SLA/HA choices depend on deployment and owner-approved objectives; unresolved scope remains closed, small rehearsal not pilot authorization.
