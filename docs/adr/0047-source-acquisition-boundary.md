# 0047: Separate upstream source acquisition from persisted snapshot reads

- Status: Proposed clarification after Slice 1; design only, not implemented or tested.
- Date: 2026-12-31
- Needed in: S08 (optional acquisition increment after S02), S10 if approved

## Context

The delivered Slice 1 `Sources/Contracts/SourceContracts.cs` defines `ISnapshotReader.ReadPageAsync(SourceReadCursor, limit, ct)`; its cursor identifies tenant, sealed snapshot and local after-row position. Mapping and Execution consume that persisted-record contract. `Sources/Application/ImportJobHandler.cs` verifies the raw object size/SHA-256, pins parser version and streams CSV. S01 does not expose an external `ISourceConnector`. Extending the local row cursor with upstream credentials, opaque remote pagination or a live read would couple deterministic replay to mutable remote data.

## Proposed decision

- Keep the existing persisted-reader semantics and immutable replay unchanged. A separate proposed acquisition connector describes source capabilities and starts/reads/verifies a bounded capture under server-resolved tenant, explicit authorization, immutable descriptor/schema/parser config, least-privilege reference and allowlist. Resume metadata is opaque/passive and contains no secrets. Mapping/Execution never invoke a remote acquisition adapter or accept its cursor.
- Adapt the existing CSV capture path without changing its hash/parser/checkpoint semantics; add one connector at a time after S02 on proven operator value. XLSX checks full raw hash and parser constraints; PG uses a proven consistent read-only snapshot/export (exported PG transaction token is not durable after exporter death); REST needs server-supported stable collection proof and no arbitrary next-URL. Read retries are bounded and cannot import the target write retry policy.
- Atomically commit accepted/rejected rows, source/page identity, content hash and cursor; identical receipts replay without duplicates, contradicting identity/hash or inconsistent/unknown anchor cannot seal. No partial capture or presumed latest snapshot can be admitted as a migration plan. Restart with a new ID if a valid original anchor cannot be established; retain old provenance. Verify full capture bounds and terminal completeness before seal. Existing target arbitration, authorization, source-version check, independent approval and reconciliation still apply.
- Acquisition and downstream learning progress/certificate effects have separate milestones; no-key core remains independent of AI/Vectigal. External reads or actual writes need separate authorization and proven contracts. A source connector does not widen target namespace or target capability.

## Planned proof (NOT RUN)

Tiny adversarial source fixture: same-count changes/reordered pages, duplicate cursor with differing digest, role/credential revoke mid-resume, snapshot token/exporter expiry, crash after page persistence. Assert no mixed seal/ready plan and zero target sends when proof is absent; exact repeat receipt preserves independently expected counts and digests; only original-anchor continuation or a new snapshot ID is safe. Regress actual CSV persisted reader, parser pin and raw hash, tenant isolation, approvals, deterministic reconciliation. Record capture samples separately from target execution. S08-T01-T04, P28/P29, P61-P63, T8-T10/T15, ADR0009/0040. S10 requires separately approved ordered-feed/delete/retention/rebaseline proof; capture success alone does not establish incremental consistency.

## Alternatives and consequence

Adding remote-read behavior to `ISnapshotReader` or falling back to fresh pages on an expired token reduces interfaces but can combine versions and break historical reproducibility. Reject both. A small acquisition seam adds a distinct contract and tests without a new service/database or changing deterministic downstream ownership. Review before implementation.

## Retrospective decision audit (post-Slice 1)

Retrospective engineering rationale; alternatives were not necessarily tested historically. The status and decision above remain unchanged; this is not implementation approval.

**Alternatives and rationale.** Acquisition captures evidence from mutable upstream; persisted sealed reads must not depend on source network. Extending local reader with remote cursor reduces interfaces but couples Mapping/Execution to network/access and mixed replay. Per-source service isolates failure but adds deployments/coordination without measured need. Stable immutable export safest without durable paging; proven stable live snapshot useful if actual contract supports it. Separate acquisition seam + unchanged local reader and one connector proof first accepts adapter and artifact costs; domain progress/certificate effects (08B) independently reviewable.

**Failure modes and proof.** Source same-count mutation/reorder, duplicate cursor different digest, PG exporter/token expiry, revoke, decompression limit or crash after persist: no consistent terminal proof means no seal or ready plan, zero sends; only identical receipt or valid original-anchor continue, otherwise new ID. **Observed:** eef8d27 `SourceContracts.cs` and `ImportJobHandler.cs`, [verification](../runbooks/slice1-verification.md) prove local persisted reader, parser/raw hash and CSV capture measurements distinct from target dispatch. No external acquisition/interface, XLSX/PG/REST contract result. S08 capture/typed downstream gates proposed. **Revisit/open:** Choose first connector upon S02 acceptance and proof/operator value; recommend stable XLSX export if available, avoiding remote snapshot lifetime, but actual proven PG/REST could justify alternative. No implicit selection/enabling. S10 requires separate ordered feed/delete/retention/rebaseline GO; capture success not feed proof.
