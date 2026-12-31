# CI and release evidence: source import, mapping and workbench

**Status: plan, not a new gate or test result.** Reference checkout: `5b7c24f`. This file explains how to verify isolated changes without blocking unrelated work. It changes neither the [workflow](../../.github/workflows/ci.yml) nor a release criterion. S02 is incomplete; no change to backend approval, dispatch, migrations or deployment is in scope.

## 1. What actually runs today

The workflow triggers on pull requests and pushes to main. It has **one sequential job** on Ubuntu 24.04, a 45-minute job timeout and cancel-in-progress per Git ref. The repository pins the [.NET SDK and test runner](../../global.json); the workflow additionally requests .NET 8 and installs Node 24.22.3. Use the pinned checkout's locks rather than upgrading tools to make a test pass.

| Existing entry point (cwd) | Evidence if green | What it does not prove |
| --- | --- | --- |
| `dotnet restore Coaequo.slnx --locked-mode` → `dotnet build Coaequo.slnx --no-restore -c Release` → `dotnet test --solution Coaequo.slnx --no-build -c Release` (root) | Restore, build and native suites on the same binaries, including tests requiring disposable dependencies | Not throughput, a deployment or a live UI journey |
| `npm ci` → `npm audit --audit-level=high` → `npm run test:ci` → `npm run build` (web) | Locked install, advisory check at run time, Vitest and Angular production compilation; [scripts](../../web/package.json) | Not a browser render or an API response |
| `npm ci` → `npm audit --audit-level=high` → `npx playwright install --with-deps chromium` → `npx playwright test --project=chromium` (tests/browser) | Browser contracts/responsive behavior of the covered scenarios; [mock and stack projects are distinct](../../tests/browser/playwright.config.ts) | Mocked responses cannot establish actual application behavior |
| `./deploy/scripts/check-supply-chain.ps1 -RequireTracked` (root); restricted SBOM generation and upload later | The tracked-tree license/privacy checks and dependency inventories actually implemented | Not a full security audit or all-environment privacy proof |
| Existing isolated stack readiness, then `npx playwright test --project=chromium-stack` (tests/browser; workflow supplies synthetic loopback environment) | Actual HTTP/browser paths covered in that suite. No remote service or customer tenant | Not every screen, language, revision or failure path. A green S01 run does not certify S02 |

Only the SBOM JSONs are explicitly uploaded (seven days); traces, raw service logs, env files and dumps are not upload targets. The workflow has a final best-effort stack stop; verify cleanup after interruption. Do not infer a run from a YAML diff. [S01 evidence and hosted run references](../superpowers/plans/00-post-slice1-gates.md) and [S02 local evidence](slice2-verification.md) describe different revisions and scopes.

### Independent fixture-integrity workflow (configured locally; hosted run not yet observed)

[Eval Fixture Integrity](../../.github/workflows/eval-fixtures.yml) is separate from the application CI workflow. It uses the same pull-request and main-push triggers, a separate cancel group, one read-only checkout and a five-minute Ubuntu job. It runs `pwsh -NoProfile -File evals/packs/course-mapping-v1/check-pack.ps1` from the repository root. This checks the development pack's fixture contract and grader controls only. It does not install dependencies, start the app, call a model, measure quality, or change which checks are required for release. No hosted result is asserted.

## 2. Queue work by dependency and risk (proposed)

| Change / cadence | Start independently | Wait for, or stop at |
| --- | --- | --- |
| Docs only, per change | Resolve relative links and verify quoted commands exist on the reviewed SHA. Record “review only”. | Hosted CI still runs as currently configured when triggered; do not relabel it as optimized away. |
| Mapping or fixture change, per PR | Portable fixture validation; independent review of expected behavior; UI compile and mocked UX may run on a separate runner. | Native checks pass, then test affected mapping/import against disposable dependencies. Wrong record counts, unexplained exclusions or text-to-number coercion block the change. |
| Workbench change, per PR | UI compile/unit and browser contract lanes on distinct runners, each with its own checkout/locked packages. Verify touched EN/VI labels, keyboard and narrow layout. | A changed UI/API boundary needs a real API-hosted synthetic browser scenario covering that change; if absent mark **not covered**, not “E2E passed”. |
| Parser/storage/provider-toolchain change, per candidate | Reuse quick PR evidence only at the same immutable SHA; compare relevant fixture counts and lock/version diffs. | Run representative fresh import/profile and interrupted/resumed synthetic read with final sealed-row totals vs independent oracle. Do not use an old running stack or real provider. |
| Capacity or regression investigation, scheduled or explicitly requested | Prepare offline fixture/seed and expected totals; identify whether measuring import-only or end-to-end. | A heavy benchmark is optional and separate. Run serially on a suitable worker; publish scope, hardware, pauses and limitations. No extrapolation to production or other features. |

**Proposed DAG:** contract review, frontend and native verification can prepare independently. Aggregate a single result for the same SHA only after all required lanes report. Inside a lane keep restore → build → no-build test ordered; do not share mutable build output across checkouts. A shared local port, database, volume or stack means **one owner and serial runs**; on distinct CI runners allocate distinct resources per run before enabling concurrency. Do not start another stack, build or heavy test on the laptop merely because multiple people are preparing docs, fixtures or test plans. This split is not implemented by the current CI and does not relax any existing required check.

## 3. Portable eval: validate the instrument before evaluating the app

1. Review the [dataset contract](../../evals/datasets/README.md). Candidate inputs, evaluator-only expected outputs and independent unseen rows are separate. The grader treats missing, null, string and numeric values distinctly. Synthetic development examples are not a held-out set.
2. Existing focused contract check from repo root: `dotnet test --project tests/Coaequo.UnitTests/Coaequo.UnitTests.csproj -- --filter-class '*PortableContractTests'`. It checks the registered manifest and grader fixtures for the [existing suite](../../tests/Coaequo.UnitTests/Evals/PortableContractTests.cs); do not claim it covers a new family until membership and assertions are verified.
3. **Future, only after a real adapter exists:** expose only allowed inputs to the pinned, offline app entry point. Run rules-only first; score observed outputs against a separately reviewed oracle and independently observed side effects. Record family/language/sample counts, abstentions, wrong actionable answers, malformed outputs, and missing observations. Include denominators, not just rates. Exclude expected/held-out material from inputs and tuning.
4. Do not promote an unavailable or incomplete evaluation. A contract pass is not accuracy, cost, latency or safety evidence. Threshold changes and corpus freeze require explicit review before viewing candidate results. No network, live key or live model is needed for fixture review.

## 4. Reproducibility, cancellation and data ownership

- **Before:** capture SHA, clean/dirty state, lockfile revision, SDK/Node/browser versions, runner OS, test selection, fixture version/seed and oracle. For a local resource-intensive run apply the project guard: at least 1.5 GiB **and** 12% RAM free, at least 5 GiB free on both C: and D:. If unavailable or machine is hot, defer. These are project comfort/headroom guards, not production sizing. Keep independent document/fixture work going elsewhere. See [local setup](local-development.md).
- **During:** record one start/end per attempt and whether the tests were real DB/API, browser mock, actual browser or just static review. Use only the run's synthetic fixtures. A sample is not a peak. Stop adding load if headroom falls; if no temperature sensor is exposed, say so rather than inferring a temperature.
- **If cancelled:** mark CANCELLED with incomplete lanes, not PASS. Do not combine a prior green attempt on a different SHA with a newer partial run. A split run on identical frozen binaries may be reported as distinct-case coverage, not as one uninterrupted green suite.
- **Cleanup:** inventory only resources created for this run. End its processes; clear its disposable fixtures after recording sanitized counts, versions and outcomes. Never prune shared Docker resources or remove someone else's dataset. Preserve exactly named inputs needed to reproduce a failure within an agreed retention window; nominate a maintainer and record expiry before keeping anything. The existing seven-day limit is for uploaded SBOMs, not for other data.
- **Publish a summary, not raw records:** case IDs for synthetic cases, totals, safe correlation handle, elapsed duration, retries/skips and result. No secrets, session data, raw source or browser traces in public artifacts. New artifacts require an explicitly reviewed allowlist and retention policy.

## 5. Evidence record and release decision

| Required field | Example form (placeholders, not a result) |
| --- | --- |
| Identity | SHA, clean/dirty, run ID or job URL, UTC, tool/fixture versions |
| Scope | Changed feature, entry point, exact selection, mock vs real dependencies, exclusions |
| Observation | Passed / failed / skipped / not run counts; expected vs actual sealed rows or mapping result; independent oracle reference |
| Disposition | PASS, FAIL, CANCELLED, NOT RUN or NOT APPLICABLE with rationale; blocker and next owner |
| Retention | Approved artifact names, expiry, cleanup verified or outstanding |

**Decision rule:** guard failure means pause; fixture/oracle disagreement means investigate; missing affected-path live evidence means no release claim for that path. A retry carries its original failure and changed conditions. Publish only what the verified SHA demonstrates. Local clean-SHA unit/architecture results, prior mixed-worktree integration evidence, a hosted job and a full candidate release are distinct levels of evidence. No new run or release is asserted by this plan.
