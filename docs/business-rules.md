# Scenario and business rules

Status: Proposed

All companies, systems, and data here are fictional.

## Scenario

Meridian Training runs two old systems and is moving to one new platform.

| System | Kind | Holds | Read or written through |
| --- | --- | --- | --- |
| Legacy TMS | Source | Learners, courses, enrollments, certificates | CSV/Excel export, later PostgreSQL |
| Legacy LMS | Source | Learner logins, learning progress | File export first, later a REST API with rate limits |
| NovaLearn | Target | All of the above | REST API (simulated) |

NovaLearn is simulated and runs in two modes: one honours idempotency keys, one does not. The second mode exists because many real targets behave that way.

Known problems planted in the synthetic data:

- The same learner has different IDs in the TMS and the LMS, and sometimes a changed email.
- Two people share a mailbox, so equal emails do not prove equal people.
- Column names are abbreviated or misleading (`emp_no`, `usr_mail`, `st_cd`).
- Dates mix `dd/MM/yyyy` and `MM/dd/yyyy`; files mix UTF-8 and Windows-1258.
- An enrollment is `Completed` in the TMS while the LMS shows 60% progress.
- Two versions of the status-code policy exist, and one is superseded.

## Keys

| Entity | Natural key within a tenant | Also stored |
| --- | --- | --- |
| Learner | Employee number | TMS ID, LMS ID, target ID |
| Course | Course code + revision | TMS ID, target ID |
| Enrollment | Learner + course + session start date | TMS ID, target ID |
| Learning progress | Enrollment + module code | LMS ID, target ID |
| Certificate | Certificate number | TMS ID, target ID |

Every record is also identified by source system + external ID. The link between that identity and the target ID is stored in a cross-reference table and is never inferred again once established.

## Who owns which field

| Data | Authority | If the target already differs |
| --- | --- | --- |
| Learner employee number, legal name, status | TMS | Overwrite only if the target value is older; otherwise open a conflict |
| Learner login email | LMS | High risk: needs approval |
| Learner display name, language, preferences | NovaLearn | Never overwrite |
| Course identity, title, revision | TMS | Overwrite if older |
| Enrollment existence and dates | TMS | Overwrite if older |
| Enrollment completion status | TMS, provided LMS progress agrees | Disagreement opens a conflict |
| Progress percent, last activity | LMS | Keep the newer activity; progress never decreases without approval |
| Certificates | TMS | Never overwrite; any difference opens a conflict |

"Older" compares the authority's own version or modification time. If either side has no trustworthy version, the difference is a conflict, not an overwrite.

## Rules

**Matching and duplicates**

- BR-01: Equal employee numbers in one tenant match automatically, unless the names conflict.
- BR-02: Email or name similarity only creates a candidate. It never merges records on its own.
- BR-03: Merging two learners always needs human approval.
- BR-04: Exact duplicate source rows collapse to one, and the count is reported. Rows with the same key but different content open a conflict.

**Null and empty values**

- BR-05: A missing column, a null, an empty string, and a placeholder such as `N/A` are recorded as different states.
- BR-06: A missing or null source value never clears a target value unless the mapping says so explicitly. Such a mapping is high risk.

**References**

- BR-07: Load order is learners and courses, then enrollments, then progress and certificates.
- BR-08: A child whose parent was not migrated is held as blocked. It is not dropped, and no placeholder parent is created.

**Versions**

- BR-09: Each record carries a source version when the source has one, and always a hash of its canonical content.
- BR-10: A record whose source version changed after approval is not written. It is marked stale.

**Deletion and retention**

- BR-11: A record missing from a later import is not treated as deleted. Deletion must be explicit in the source.
- BR-12: Deletions become a deactivation in the target. Hard deletion is out of scope.
- BR-13: Raw snapshots and sampled values have a configurable retention period. Audit events keep hashes and identifiers after the content is purged.

**Partial migration**

- BR-14: A failed record does not roll back records already written. The run ends as partially completed and lists every unresolved record.
- BR-15: A run never ends as completed while a record has an unknown outcome. If lookups are exhausted, it ends as partially completed and names that record. The unresolved target identity remains owned across terminal plans; independently approved imports or child plans must not bypass that hold. Approval binds the validated target namespace and exact outbound payload digest; see [production safety contract](production-safety-contract.md).

**Approval**

- BR-16: Every plan needs approval. These items are also listed individually in the request, with their evidence: learner merges, login email changes, clearing values, deactivations, policy exceptions, AI-originated mappings, and any run above the tenant's record threshold.
- BR-17: The requester cannot approve their own request.
- BR-18: An approval covers one exact content hash and expires. If the source, mapping, or policy changes, it is void.

## Transformation operations

Mappings may only use these operations. Each has typed inputs, typed parameters, and deterministic output.

`copy`, `trim`, `normalizeCase`, `normalizeEmail`, `parseDate(format)`, `parseNumber(culture)`, `mapValue(table)`, `concat(separator)`, `split(separator, index)`, `constant(value)`, `defaultIfMissing(value)`, `lookupReference(entity)`

An unmapped code in `mapValue`, or a date that does not parse, is an error on that record. It is never guessed.
