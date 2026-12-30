# 0010: OpenID Connect with a session on the server

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 1

## Context

Approval only means something if we know who approved. A role that was taken away must stop working at once.

## Decision

- Sign in with OpenID Connect, code flow and PKCE. Use Dex with sample users locally.
- Keep the session in PostgreSQL. The browser gets only a random ID in a protected cookie.
- Keep roles in our database and read them for each request.
- The API serves the workbench, so there is one address.

## Advantages

- A script in the page cannot take a token elsewhere.
- Removing a role takes effect on the next request, which failure test P13 needs.
- The same model as the Tollgate console. One person can use both with one identity provider.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Tokens in the browser | No session table | A stolen token works anywhere until it expires |
| Local passwords | No identity provider needed | Security code that a company would replace |
| Roles in the token | No database read | A removed role lives until the token expires |
| Keycloak | More complete | Heavier to run, and nothing here needs it |

Costs that we accept:

- One more container locally.
- One database read for each request.

## How we check it

Browser test with two people: one requests, the other approves, and the first cannot.

## Reconsider when

Machine clients need to approve something.
