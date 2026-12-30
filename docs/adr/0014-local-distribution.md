# 0014: Run locally, with recorded AI answers

- Status: Accepted by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

Other people should be able to try the project without an account, a key, or cost. A public site would need protection from strangers and a monthly budget.

## Decision

- One Docker Compose command starts everything with sample data.
- Without an API key, the AI steps of the sample scenario replay real answers that were recorded earlier. The interface says so on each of them.
- A request without a recording fails with a clear message. Nothing is invented.
- With a key, the same screens call the real model.

## Advantages

- Anyone can follow the whole scenario free of charge.
- The demonstration does not depend on a provider being available.
- CI uses the same mechanism.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Public website | No installation | Needs hosting, abuse protection, data cleanup, and cost limits. It is planned later as separate work |
| Key required | Always real answers | Most visitors would stop there |
| Fake answers written by hand | Easy | Would show quality that no model delivered |

Costs that we accept:

- Replay only covers the sample scenario.
- Recordings must be renewed when prompts change.
- The first start downloads a model file for embeddings.

## How we check it

CI starts the demonstration without network access to any AI provider and walks through it.

## Reconsider when

Public hosting starts. It then needs: separate throwaway tenants, automatic cleanup, limits per visitor, a hard AI budget, and a new review of the threat model.
