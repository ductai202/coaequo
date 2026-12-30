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
