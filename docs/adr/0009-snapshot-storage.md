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
