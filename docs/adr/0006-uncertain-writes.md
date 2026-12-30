# 0006: Record the intention first, then resolve what is uncertain

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

A worker can die after the target accepted a write and before we stored that. From our side this looks the same as never having sent it.

## Decision

- Save each item as `Sending` before calling the target, and never hold a transaction during the call.
- Compute the idempotency key once, with the plan, and store it.
- If the target honours the key, send again with the same key. If not, look the record up by its source ID, wait, look again, and only then retry.
- What cannot be proven stays `Unknown` and is shown to a person.

## Advantages

- No write is ever forgotten, because the intention was saved first.
- The guarantee is stated per target instead of promised in general.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Retry and hope | Simple | Creates duplicates on targets without idempotency |
| Mark as failed and stop | Never duplicates | Many records that were written would be reported as failed |
| Distributed transaction | Real atomicity | Web APIs do not take part in one |

Costs that we accept:

- One extra commit for each batch.
- Without idempotency support, a very late request can still create a duplicate. It is detected afterwards, not prevented.

## How we check it

Failure tests P5, P6, P8, and P9, against both modes of the simulator.

## Reconsider when

A real target offers a better way to query an outcome.
