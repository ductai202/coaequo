# 0023: Save an investigation after each step

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 5

## Context

A worker can stop during an investigation. Starting again repeats cost, and could exceed the limits.

## Decision

- After each model answer and each tool result, save the conversation and used limits in PostgreSQL.
- A lease, as for batches, lets one worker continue.
- Repeat an interrupted step. This is safe because the tools only read.
- Remove the content after the retention period, and keep the evidence and the result.

## Advantages

- Limits hold across restarts.
- The interface shows the same steps live and later.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Memory only | Simple and fast | A restart loses the work and resets the limits |
| Checkpoints of Agent Framework workflows | Ready-made | We could not confirm how far they go in .NET. The trial in slice 5 checks it |
| Temporal | Strong guarantees | A large system for one short workflow |

Costs that we accept:

- Saved conversations contain masked record data and need protection and cleanup.
- A step that was interrupted may be paid twice. The budget counts both.

## How we check it

Failure test P27 kills the worker at each step.

## Reconsider when

The framework offers the same in .NET with less code.
