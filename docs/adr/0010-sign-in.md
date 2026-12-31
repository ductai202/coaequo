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

## Post-Slice 1 review (2026-12-31)

### Retrospective decision review
OIDC authorization-code+PKCE delegates authentication; a same-origin server session in PostgreSQL stores the random session-key hash, CSRF token, actor and tenant/platform scope. The browser receives a protected session cookie, not transferable provider tokens. `DatabaseTicketStore` resolves current DB roles; privileged actions must still recheck actors at transaction and final-send gates. Browser bearer tokens can support external clients but make credential storage, revocation and audience controls independent concerns; external IdP with app-issued stateless JWT avoids the session lookup but stale role claims require introspection or short lifetimes; a larger IdP deployment may be warranted for real federation/MFA but not the synthetic Dex scenario. Keep the same-origin session for humans; machine-client identity is a separate ADR when needed.

**Costs and failure limits.** XSS cannot simply read an HttpOnly credential but can act through an authenticated browser; CSRF, CSP, secure cookies and strict API authorization therefore remain necessary. A DB-backed revocation prevents future authorized transitions when checked; it cannot retroactively revoke a remote operation authorized before the final send gate. Avoid raw session/credential logs and tenant content in platform endpoints. Session expiry and approval expiry are distinct: renewal is only exact unchanged Paused scope, independent decision and explicit resume, not new authentication via an old grant. T02/T03 use membership/account locks around policy and conflict decisions, not merely a stale session role.

**Evidence and gate.** [S01](../runbooks/slice1-verification.md) records actual Dex Engineer/Approver/Operator sessions, independent approval/self-denial, platform scope, three real hosted browser journeys and final resumed 100k separate actor authorization. Source/role-array and approval query failures were corrected with regression evidence. [T02–03](../runbooks/slice2-verification.md) includes current Steward revoke/audit races and real PG+TestServer role and tenant isolation; not actual Dex UI for all S02 screens. Before pilot prove HTTPS/cookie/proxy configuration, session expiry/signout/rotation, CSRF and role revocation at actual endpoints, restore-time revalidation of current revocations, and resource limits. Reconsider machine-to-machine OIDC clients only for scoped integration requirements; do not reuse human approval permissions for automated agents.
