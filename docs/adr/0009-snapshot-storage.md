# 0009: Raw files in object storage, rows in PostgreSQL

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

An import must be repeatable and provable. The original file is evidence, and rows must be queried and joined.

## Decision

- Keep the original file, with its SHA-256 hash, in S3-compatible storage.
- Keep parsed rows as `jsonb` in PostgreSQL, under a sealed snapshot.
- Use the plain S3 API. SeaweedFS is the candidate for local use, confirmed in slice 1.

## Advantages

- Any parsed value can be compared with the original bytes.
- Changing storage in a company is configuration.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Everything in PostgreSQL | One system less | Large files bloat the database and its backups |
| Only files, read each time | Cheap | Profiling, matching, and reconciliation need queries |
| Typed tables for each dataset | Fast and strict | Schemas are unknown before import, so tables would be created at runtime |
| MinIO locally | Best known | Its free edition has been reduced. Its state is checked again in slice 1 |

Costs that we accept:

- Rows exist twice until retention removes them.
- `jsonb` needs more space than typed columns.

## How we check it

Import 100,000 rows, and compare a sample with the file.

## Reconsider when

Snapshot size becomes a measured problem. Partitioning comes first.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
Immutable original bytes plus queryable parsed records let a reviewer trace each source value without rereading an entire CSV. SeaweedFS S3-compatible storage is the observed synthetic local backend; PostgreSQL owns metadata, hashes, sealed state, records and profiling. A single PostgreSQL bytea store simplifies backup boundaries but bloats DB and affects queries under large loads; object-only streaming lowers database storage but repeatedly parses data and makes joins/reconciliation harder; a typed table per known source might improve predicate performance but conflicts with varying schemas and demands measured migration/partition design. Retain object + parsed snapshot until size/query evidence indicates a specific hot path.

**Costs and failure limits.** Object write and PostgreSQL seal are not one distributed transaction: partial upload, missing object, digest/ETag mismatch, stale import lease, storage startup, duplicate bytes in different connections and retention must be handled without falsely sealing or conflating provenance. Sealed snapshots are immutable. T01 adds typed source connection/system/entity and row identity/projection; equal content across different connections is not interchangeable, and TargetExport is read-only evidence, not an authorized write source. [ADR 0047](0047-source-acquisition-boundary.md) keeps acquisition separate from persisted reader. Plain S3 compatibility does not mean all endpoints handle multipart/consistency/checksum semantics identically. Restore must verify an object manifest and external-effect state per [ADR 0042](0042-recovery-quarantine.md).

**Evidence and gate.** [S01](../runbooks/slice1-verification.md) records real PG/SeaweedFS source-only 100k trial (113.87s, 148,213,760 B sampled test-worker peak) plus complete synthetic 100k execution/trace. Earlier fixture startup transport resets caused integration failures; bounded authenticated PUT/read-back startup probe fixed the tested fixture without weakening source assertions. [T01](../runbooks/slice2-verification.md) exercised real typed TestServer/PG/S3 imports and resume/legacy compatibility; S08 real connector acquisition and S09 PITR+object restore drill are pending. Reconsider storage/partition/index/retention only with measured object size, query latency, DB backup/restore time and access requirements; run missing/corrupt object, multipart resume, tenant scope and restore quarantine tests before a new storage backend or retention policy enters a pilot.
