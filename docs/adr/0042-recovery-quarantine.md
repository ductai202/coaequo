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
