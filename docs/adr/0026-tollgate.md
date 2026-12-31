# 0026: Tollgate as an optional route that both sides understand

- Status: Accepted by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 7

## Context

Tollgate is a separate AI gateway with keys, budgets, and fallback for each tenant. Coaequo must work without it. Together they should be more than a changed address.

## Decision

- Each tenant has one AI route: `direct`, `tollgate`, or `replay`.
- For Tollgate, each tenant has its own key, stored as a secret. Coaequo cannot create keys.
- On this route our fallback, tenant budget, and response cache are off. We retry only a 429 that allows it, and never when `x-should-retry` is `false`.
- Errors keep their meaning: a used-up budget is shown as such, and mapping by hand continues.
- Store the request ID of each call. If a read-only identity is configured, show its cost from Tollgate. Otherwise show a link.
- Send the trace context, so one trace covers both systems.
- Embeddings stay local.

## Advantages

- One customer that uses up its budget does not affect another.
- A person can go from a proposal to the exact call and its cost.
- Neither project needs the other to run.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Change only the address | Almost no work | All tenants share one key, and errors and costs stay unclear |
| Require Tollgate | One path to test | Coaequo could not run alone |
| Keep our fallback on top | Protects against an outage of Tollgate | Two layers repeat calls that may already be billed, and a direct call would go around the budget |
| Coaequo creates keys by itself | Smoother setup | It would need administrator rights in Tollgate |

Costs that we accept:

- Three routes to test.
- If Tollgate is down, AI is off for these tenants. The rest continues.
- Tollgate supports a subset of the OpenAI format and drops reasoning of Anthropic models between tool calls.
- Its contract still changes. Tests pin one released version.

## How we check it

Both systems run together in CI. Tests cover a used-up budget, a revoked key, an unknown provider outcome, a broken stream, and two tenants. Evaluation compares direct and Tollgate.

## Reconsider when

Tollgate adds embeddings, or keeps reasoning between calls.

## Retrospective review (2026-12-31; explanatory, not a new decision)

Historical Tollgate now refers to Vectigal; compatibility names remain per [0044](0044-vectigal-control-ownership.md). The decision remains independently runnable apps, not a shared DB or second upstream control plane. Direct mode Coaequo owns the direct adapter/accounting; Vectigal mode gateway owns upstream deployments/keys/routing/fallback/rate/monetary ledger; Replay has no live calls. Coaequo always owns current app scope, context/job limits and business validation.

Alias/key and returned policy header are not a guaranteed remote policy/deployment lock. Record request ID and observed compatible capability/policy; final served identity/usage only if verified, ambiguous stays unknown. No direct escape hatch, duplicate reservation or unknown repeat. Outage leaves manual workflow; explicit versioned route change for new compatible scope, not hidden recovery. Mode-aware UI denies gateway upstream changes, separate authorized read-only cost grant if needed.

**Trial:** actual pinned compatible gateway release, two tenant bindings/aliases, key revoke, exhausted budget/429 unsafe retry header, pre/post-output fallback drift, broken stream, gateway unavailable, explicit CAS route change and no duplicate charge/call. Direct/gateway same budgeted eval, replay CI offline. **Evidence:** Coaequo S07 integration and billing parity NOT RUN; gateway behaviors above are historical context, not proof for this release. Reconsider remote control/embeddings only via separately approved verified contract/security review.
