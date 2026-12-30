# 0001: One codebase, two processes

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

The system has interactive requests and long background work. They need to scale and fail separately. One person builds it.

## Decision

- Build a modular monolith with one PostgreSQL database.
- Run it as two processes: an API and a worker.
- Give each module its own namespace and database schema. Architecture tests check who may use whom.
- Two dependencies are forbidden: Intelligence to Execution, and Execution to Intelligence.

## Advantages

- A plan, its approval, and its audit event change in one local transaction.
- A crashed or overloaded worker does not take down the workbench.
- The rule "AI cannot write to the target" is a failing build, not a convention.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Microservices per module | Independent releases and scaling | Needs distributed transactions or sagas for steps that must be atomic, with no team that benefits |
| One process | Simplest to run | A migration competes with web requests, and killing a worker cannot be shown without killing the site |
| One project per module from the start | The compiler enforces boundaries | More ceremony than two processes need. We move there if tests prove too weak |

Costs that we accept:

- Both processes are released together.
- A slow query in one module can affect all of them.

## How we check it

Architecture tests in slice 1, including one deliberate violation that must fail.

## Reconsider when

One module needs a different release rhythm or a different resource profile, shown by measurement.
