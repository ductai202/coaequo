# 0028: OpenTelemetry, without content

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

One run passes through the API, a queue, workers, a model, and a target. Prompts and records contain personal data.

## Decision

- Use OpenTelemetry for traces, metrics, and logs, with Prometheus and Grafana locally.
- Store the trace ID with jobs, batches, and AI calls, so a restart does not break the link.
- Never record prompts, answers, or field values by default.
- IDs go to traces and logs, not to metric labels.

## Advantages

- A person can follow one record from import to the target.
- It connects with the traces of Tollgate.
- A leak through monitoring needs a deliberate setting.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| A special platform for AI traces | Better views of prompts | Needs content that we do not want to export |
| Logs only | Simple | Cannot show time across processes |
| Vendor agent | More features | Visitors would need an account |

Costs that we accept:

- Finding a bad prompt is harder without its text. A tenant can allow short storage in the database for this.
- Names for AI telemetry still change between versions.

## How we check it

A test puts known marker texts into prompts, records, and keys, and searches all telemetry for them.

## Reconsider when

The conventions become stable, or operators miss something.

## Retrospective review (2026-12-31; explanatory, not a new decision)

Allowlisted metadata is the boundary, not just avoiding bodies. URLs, headers, query parameters, exception/SQL strings, trace attributes and labels can contain identities/credentials. Opaque correlation, typed operation/outcome, bounded timing/count dimensions; use scoped fact/audit detail rather than raw business IDs/content. Optional content retention is a separate explicit data policy, not exporter body logging.

**Observed adverse evidence:** [S01 privacy verification](../runbooks/slice1-verification.md) found synthetic employee keys in default HttpClient target URL logs, despite no body/key logging. P51 reproduced and fixed default simulator-client loggers; a baked 8-row smoke found zero of 22 tested marker types across 916 log lines. A bounded resumed 100k segment scan found zero of 47 exact synthetic markers. These are scoped post-fix samples, not certification of earlier pre-redaction runs, all telemetry or external exporters.

**Remaining trial:** markers in paths/headers/prompts/tool results/provider errors and every sink on actual AI/gateway path; trace continuity across retry/restart, bounded dimensions, no raw creds in artifacts/dashboards. [0037](0037-release-guardrails.md) blocks release on leak. AI/production exporter SLO/access/retention gates NOT RUN. Reconsider instrumentation on a measured diagnostic gap with privacy-safe fields; content storage needs explicit scoped approval.
