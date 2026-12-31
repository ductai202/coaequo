# 0012: Angular for the workbench

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

About 20 screens with forms, tables, live progress, and two languages. An early draft proposed React.

## Decision

- Use Angular 22 with TypeScript, and serve the built files from the API.
- Support English and Vietnamese from the first screen.
- Test components with Vitest and whole flows with Playwright.

## Advantages

- The Tollgate console uses the same tools, so sign-in, language switching, and browser tests can be reused.
- Routing, forms, and HTTP come from one source, with one way to do each.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| React with Vite | Larger ecosystem, and more examples | Each project chooses its own router, forms, and data layer, and nothing could be shared with Tollgate |
| Blazor | C# in the browser too | Smaller ecosystem. The claim of this project is about AI and backend, and a TypeScript client proves the API is usable by others |
| Razor Pages with htmx | Little code | Live investigation and the mapping screen need real client state |

Costs that we accept:

- More structure than a small interface needs.
- The two products must look different on purpose, although they share tools.

## How we check it

The first slice delivers five screens with browser tests.

## Reconsider when

None planned. Changing later would mean rewriting the interface.

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
The actual package manifest pins Angular 22.3.2, typed TypeScript contracts, routing, forms, Vitest and Playwright; built UI is hosted from the API. The owner approved a 21-screen EN/VI design direction, not completion of every screen. Stable server action lists and versioned commands are important for migration/approval/reconciliation: client state must never imply permission, stale data must be discarded, and unknown/held items remain explicit. React offers viable components and tooling but would require choosing compatible routers/forms/data conventions; Blazor shares C# types and could suit a small team but changes UI stack and browser test workflow; server-rendered pages simplify static administration but make evidence-ledger interaction, locale and long-running progress state more awkward. Retain Angular, avoiding a framework migration without a concrete measurable benefit.

**Costs and failure limits.** Dependency lock/security updates, bundle size, mobile reflow, keyboard/dialog focus, bilingual long text, stale state and network denial paths require ongoing testing. No authorization in the SPA alone: backend current roles, CAS and RLS decide all writes. Distinguish browser mocks from actual API-hosted authenticated flow. Use partial screen delivery rather than claiming all 21 implemented; preserve private mockups outside public repo. Shared framework with Vectigal does not imply shared UI or database.

**Evidence and gate.** [S01](../runbooks/slice1-verification.md) records locked Angular production build, 6 Vitest and 30 controlled browser cases on the renewed revision, separate actual 3/3 API-hosted sessions/journey and hosted CI. [T01–03](../runbooks/slice2-verification.md) records typed dataset/conflict mock browser evidence (11+12 distinct T03 regression/new cases) and production build; not complete actual S02 UX. T03 exposes masked entity/field evidence and no SelectVerifiedLink authority until tested backend proof. S02 T04–09 must deliver compatible V1/V2 views, actual authenticated E2E, EN/VI, 320px/200% zoom, keyboard, role/unauthorized and stale/unknown behavior. Reconsider specific framework/library or state pattern only if measured accessibility, maintenance, performance or supported-version constraints cannot be addressed incrementally; preserve server contract and require equivalent real flow evidence.
