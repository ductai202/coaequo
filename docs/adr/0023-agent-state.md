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

## Retrospective review (2026-12-31; explanatory, not a new decision)

Durable recovery is structured state, not unrestricted conversation memory. The historical instruction to repeat an interrupted step is not permission to resend an uncertain model request: [0032](0032-context-budget.md) refines it with durable reservations/unknown usage and no auto-repeat of partial/unknown calls. Read-only tools do not write, but each repeated read still requires current authorization/eligibility. Lease loss cannot recall an already admitted remote call.

Persist job/step/attempt IDs, scoped evidence refs/result digest, policy/config/context revisions, used/reserved limits and typed unknown/terminal reason; no unconstrained raw history as authority. Late settlement belongs to original attempt once; no stale worker continuation or limit reset. Retention/current reads per [0046](0046-retrieval-activation-and-immutable-facts.md); deleted/revoked evidence is not resurrected through checkpoints.

**Trial:** P27 kills before request, after dispatch/before checkpoint, after tool, replacement worker and late receipt. Assert no duplicate settlement/authority, original quota, unknown reserved, exact refs/current policy or abstention; retention/revoke during idle/reconnect, tampered checkpoint/foreign scope. **Evidence:** S01 migration lease/approval history is not agent checkpoint or model-charge proof; S05/S06 NOT RUN. Framework checkpoint change only with equivalent observable guarantees and reviewed scope.
