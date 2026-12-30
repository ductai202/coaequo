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
