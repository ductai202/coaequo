# Data pipeline incidents: import, profile and dependent services

Use this playbook when the **source side** of a migration stops making progress. Start with the affected stage, not a service restart. A green host is not proof that a particular snapshot sealed. This guide does not authorize production changes.

**Evidence status (baseline `5b7c24f`).** Import limits, scoped admission, durable checkpoints, verified object reads and sealed profile visibility are implemented. [Slice 2 verification](slice2-verification.md) records earlier synthetic PostgreSQL/S3 runs, including [resume and duplicate-scope cases](../../tests/Coaequo.IntegrationTests/Sources/ImportResumeTests.cs). The recorded passing tests are not production incident drills. Sustained fairness, production alert thresholds, provider recovery and production restore times are **not established here**.

## First five minutes

1. Assign a tenant Engineer for the snapshot, a platform operator for dependency health and one incident lead for updates. Most incidents need only the first role. Give platform operators aggregate timing/status, not raw tenant rows.
2. Record UTC time, environment/build, scoped snapshot reference, stage, revision, counts (read/accepted/rejected), error code and last observed progress. If available to the authorized Engineer, retain original file length, digest, dialect/parser revision and source declaration in the restricted incident record. No raw CSV, object keys, credentials, personal values or prompt text in shared logs.
3. Compare two observations before calling slow work stuck. Check host liveness and readiness using [local development](local-development.md), worker availability and available disk/RAM. Check the profile for the **same snapshot**; unrelated jobs and broker queue length cannot establish its outcome.
4. Stop new uploads from the affected source while triaging. Keep unaffected reads/tenants available where safe. Do not force a seal, clear checkpoints, purge the queue or change storage contents. If the scope is unknown, escalate before recovery rather than guessing.

## Choose the recovery path

### A. Import or profile stopped progressing

- **Distinguish progress from failure.** `Importing` and `Profiling` are not terminal. Record two samples; under load or after a restart a worker may still hold its lease. If the host stopped, ask the platform operator to recover only the affected service when capacity is safe; see [worker recovery](worker-recovery.md).
- **Recover the existing snapshot.** A worker can reclaim eligible work and continue from committed progress. Do not upload another copy or manually offset the cursor. An incomplete profile is not usable input. If the durable state is `Failed`, read the specific reason: use section C only for `object_read_unavailable`; malformed inputs follow B.
- **Verify.** Same snapshot seals, profile reports complete, read = accepted + rejected, and rejection reasons are accounted for. Compare expected row count and field metadata with the source owner's authorized manifest. A count match alone does not establish content correctness. If state/revision/progress diverge, leave the incident open.
- **Synthetic reference:** the existing resume test observes 2 committed data rows before interruption, then 5 read / 4 accepted / 1 rejected after recovery, without counting committed rows twice; a later worker poll found no eligible import. These are fixture expectations, not an SLA or a reason to ignore a rejected production row.

### B. Upload too large, invalid dialect/header or rejected rows

- **Triage.** Record the error code and declared encoding/delimiter, size and current configured limit, not sample values. `upload_too_large` is a size refusal; the raw-file default is 100 MiB (deployment may differ). `csv_invalid_encoding` and `csv_invalid_header` are parser failures. A sealed file with a row rejection such as `csv_extra_columns` is a different outcome.
- **Stop/recover.** Stop resubmitting identical invalid bytes. Source owner corrects the export or supplies approved partitions with explicit coverage/no overlap; avoid slicing arbitrary raw lines because quoted CSV fields can span lines. Do not silently change the application's limit, delimiter or source identity. Do not repair a sealed snapshot in place.
- **Verify.** Engineer imports the corrected export with its own provenance, accounts for corrected and excluded rows, and verifies the resulting profile. Preserve the original outcome/reference if a snapshot was created; an HTTP refusal is not proof one exists. Until the source owner accepts the discrepancy, do not treat a successful upload or partially accepted file as data-complete.

### C. Object store unavailable or bytes differ

| Observed stage | Action and evidence before proceeding |
|---|---|
| Upload returns `object_upload_unavailable` (503), or an interrupted upload is still `Receiving` | Stop new uploads. Storage operator checks service availability, capacity and authorized diagnostics. Engineer checks durable snapshot status before any new submission. `upload_in_progress` means an existing receive is not yet resolved. Do not treat an upload failure as a resumable worker read. After service recovery and resolution of the earlier receive, submit the verified original under the normal duplicate policy and track the returned reference. |
| Worker reports `object_read_unavailable` | While work is still active, let its bounded retry policy run. If it becomes `Failed`, repair storage availability first. Only the tenant Engineer uses the server-offered resume action for that failed snapshot with its current revision. On conflict, refresh status instead of looping. The worker verifies original length and digest before parsing. |
| `object_length_mismatch` or `object_integrity_mismatch` | Stop this snapshot; this is a data integrity finding, not ordinary transient downtime. Preserve the two evidence sources, investigate with storage and source owners, and reconcile exact bytes against the authorized original. Do not overwrite an object, edit the recorded digest or relabel it a transient failure. If a replacement import is justified, retain the original failure and explicitly link the replacement in the incident record. |

Service-live or a successful bucket listing is insufficient: require a verified read on the appropriate path and a sealed, accounted-for profile before declaring the affected import recovered. See [snapshot storage ADR](../adr/0009-snapshot-storage.md), [object adapter](../../src/Coaequo.Modules/Sources/Infrastructure/RawObjectStore.cs) and [worker handler](../../src/Coaequo.Modules/Sources/Application/ImportJobHandler.cs).

### D. Intake saturation or shared host pressure

- **Separate two faults.** `import_queue_full` (429) currently guards four active imports **per tenant** at admission, including resume; it is not a provider rate limit or proof of global resource exhaustion. A different tenant slowing down while host resources fall is a separate shared-capacity incident. See the [source service](../../src/Coaequo.Modules/Sources/Application/SourcesService.cs).
- **Protect the host.** Defer new heavyweight imports/benchmarks before increasing workers. Check oldest waiting age and read/control responsiveness alongside free RAM, disk/IO and DB pool wait where available; note missing measurements. Do not kill unrelated applications, remove evidence or delete volumes. Avoid large retries while memory or disk headroom is still falling.
- **Verify.** Two spaced samples should show a draining backlog, progress in previously delayed work, healthy interactive reads and stable resources against the environment's agreed baseline. Use scoped status only, not another tenant's payload. No safe baseline or persistent starvation: keep bulk intake limited, record the missing measurement, escalate to the capacity owner.
- **Boundary.** Small fairness cases exist; [ADR 0041](../adr/0041-scoped-work-admission.md) calls for measured multi-worker/noisy-neighbor tests. Do not publish a cluster throughput number or a production SLO inferred from a laptop.

### E. AI provider unavailable or quality declines (future operating procedure)

**Design only; no live route or provider test in this playbook.** If an advisory feature later returns 429s/timeouts, empty evidence or rising abstentions, isolate it from source ingestion. Capture aggregate counts, time window, local route revision and mode, without prompts, keys or learner records. The expected degraded path is a clearly unavailable/abstaining suggestion, not a fabricated mapping. Keep verified deterministic work available where independent.

- In Direct mode, the designated provider owner reviews the allowed route. In Vectigal mode, the gateway owner handles upstream health; do not silently switch to Direct. Replay measures fixture behavior only.
- Before re-enabling affected suggestions: verify an authorized candidate against the agreed synthetic baseline, compare quality/abstention, bounded cost and latency, and record reviewer, revision and result. A passing replay is not a live recovery observation. Leave old observations attached to their original revision. [Control ownership](../adr/0044-vectigal-control-ownership.md) and [operations design](../operations.md) define the boundaries.

## Communicate, recover, hand back

**Update template:** `UTC | affected stage and scoped reference | user-visible impact | known / unknown | action + owner | next update time`. Example: “09:15 UTC, import paused; no complete profile yet. The Engineer is checking the original file with Storage. Other workloads are healthy in the checks so far. Next update 09:30 UTC.” Use agreed update times, not invented ETAs.

**Closure record:** attach the last bad and first good observation, evidence of correct input identity and reconciled source counts, unresolved rejection reasons and the source owner's disposition. Record who restored what, elapsed time, any residual backlog and a follow-up owner. If a retry or replacement fails its checks, stop the new work and preserve both histories; rollback is not deleting source evidence. Record planned drills and missing signals as open actions, not successful recoveries.
