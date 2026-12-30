# 0004: CAP for messages and the outbox

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

A state change and its message must not drift apart: no message for a rolled-back change, and no change without a message.

## Decision

- Use CAP with its PostgreSQL storage and RabbitMQ transport.
- Publish inside the same transaction as the state change.
- Keep handlers thin: they wake a claim loop and return.

## Advantages

- The outbox, retries, and storage are ready, under the MIT license.
- Version 10 supports .NET 10.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| MassTransit 9 | Richer features and a larger community | Needs a commercial license since version 9 |
| MassTransit 8 | Free and well known | Only receives maintenance |
| RabbitMQ client with our own outbox | Full control and no dependency | Rebuilds something that exists. ADR 0003 already keeps correctness out of the messaging library |

Costs that we accept:

- CAP brings its own tables and dashboard, which must stay private.
- A second transport would be tied to what CAP supports.

## How we check it

Kill the process between commit and publish: the message must still arrive.

## Reconsider when

CAP blocks a needed feature or is no longer maintained.
