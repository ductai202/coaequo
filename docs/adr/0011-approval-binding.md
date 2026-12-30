# 0011: An approval covers exact content

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

If someone approves a plan and the plan then changes, the approval says nothing about what will run.

## Decision

- Compute one hash over the snapshot, mapping version, policy version, items, and thresholds.
- The approval stores this hash and an expiry time.
- Check hash, expiry, policy, and the approver's role at start and before each batch.
- One database constraint allows one decision for each request.

## Advantages

- Changing anything after approval stops the run without anybody noticing first.
- The audit log can prove what was approved.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Approve a plan by ID | Simple | The content behind the ID can change |
| Freeze the plan after the request | No hash needed | Policies and source data still change outside the plan |
| Sign each approval cryptographically | Protects against a database administrator | That risk is accepted in the threat model |

Costs that we accept:

- A harmless change also needs a new approval.
- The order of fields in the hash must stay stable between versions.

## How we check it

Failure tests P12, P13, and P16.

## Reconsider when

People approve the same unchanged work again and again.
