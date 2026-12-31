# Local development (synthetic Slice 1)

**Status: first-run and troubleshooting runbook for the checked-in local Compose configuration.** This document describes commands/configuration; it is not proof that the full deployment, login, migration, load or recovery drill has passed. Inspect the latest local test and smoke report. No real data/tenant credentials, provider keys, live AI or public deployment.

## Prerequisites and setup

- Windows PowerShell (or adapt equivalent shell), a Docker Linux engine and Docker Compose v2. Use the repository's pinned SDK in `global.json` (.NET 10.0.405 when authored; Microsoft.Testing.Platform) and the Node engine declared by `web/package.json` (22.22.3+/24.15.0+/26+ according to that package). Do not change the machine or install dependencies without permission. SDK and package pin/locks live in repository, no arbitrary global npm install.
- From repository root, verify the current checkout and available tools (`dotnet --version`, `node --version`, `docker version`, `docker compose version`). The local toolchain observed for T04 used Docker Engine 24.0.6/Compose 2.22.0. For Testcontainers on that older compatible daemon, a process-scoped `$env:DOCKER_API_VERSION = '1.43'` may be required; set it only after confirming compatibility. This is not a general dependency on that variable, and Docker CLI itself does not require it. Do not set a persistent machine-wide environment override.
- `deploy/scripts/new-local-config.ps1` generates ignored `deploy/.env`, `deploy/.env.dex.json` and `deploy/.env.s3.json` once (never overwrites existing settings). For a read-only stack omit dispatch switch; for the explicitly authorized isolated synthetic migration demo use:
```powershell
powershell -NoProfile -File deploy/scripts/new-local-config.ps1 -EnableSyntheticDispatch
docker compose --env-file deploy/.env -f deploy/compose.yaml config --quiet
docker compose --env-file deploy/.env -f deploy/compose.yaml up -d --build
docker compose --env-file deploy/.env -f deploy/compose.yaml ps -a
```
If the credentials already exist, skip generation and verify the existing stack/scope. Don't rotate by deleting ignored config files while persistent volumes exist. Never print the populated `docker compose config` or inspect/output credentials/environment dumps in chat or telemetry. `-EnableFaultControls` is a separate option only for deliberately authorized Development/Testing simulator drills (fault token is distinct from per-namespace access token). Default normal demo should not expose fault controls.

The local services are `postgres`, `broker` (RabbitMQ), `object-store`, `dex`, `target-db` (separate private PostgreSQL for simulator), `target`, one-shot `migrate`, `api`, `worker`. The one-shot migration must complete successfully before API/worker admit work; it uses separate privileged migrator credentials, not the app/worker DB roles. App/identity/platform/discovery/CAP roles and connections are explicit in config. Never substitute a database owner to bypass role errors. Only the API/web loopback `http://127.0.0.1:5080` and Dex loopback `http://127.0.0.1:5556` are mapped; dependencies and synthetic target remain private to the stack. Do not change binding to public interfaces.

## Inspect health, login and sample

```powershell
powershell -NoProfile -File deploy/scripts/check-local.ps1
Invoke-RestMethod http://127.0.0.1:5080/health/live
Invoke-RestMethod http://127.0.0.1:5080/health/ready
docker compose --env-file deploy/.env -f deploy/compose.yaml ps -a
```
Expect live host and ready dependencies/migration (inspect actual status; ready is not proof of all business workflows). Open http://127.0.0.1:5080 in a local browser for the Angular workbench served by the API. Login through Dex OIDC / PKCE. Generated synthetic users have addresses `coaequo-engineer@example.invalid`, `coaequo-approver@example.invalid`, `coaequo-operator@example.invalid`, `coaequo-auditor@example.invalid`, `coaequo-tenant-admin@example.invalid`, `coaequo-platform@example.invalid`, `coaequo-tenant-b@example.invalid`. Their distinct generated local passwords are stored only in ignored `.env` variables named `COAEQUO_DEMO_PASSWORD_*` (the suffix uses uppercase underscores). Retrieve locally only if authorized; do not copy credential values into this repo, runbook, CI or shared messages. Use separate requester, approver and operator sessions; platform account is metadata-only, not tenant operator. No login bypass, real emails or provider keys.

The generator accepts explicit seed, row count and **new** output directory:
```powershell
dotnet run --project src/Coaequo.DataGenerator -- --seed 42 --rows 10000 --output artifacts/slice1-seed42-10000
```
Generate 100k in a different new path only when resource/running time approved; fixture generation timing/size/hash is not a migration benchmark. Always identify dataset manifest, seed/hash and scope when importing. Workbench path (expected only after current S01 implementation verified): select synthetic source/tenant -> import and profile sealed CSV -> rules-only mapping review -> validate immutable migration plan -> different approver -> authorized operator execute -> reconcile identity/field values and audit. Any unsupported case is blocked/held with evidence; no UI mock, partial deployment or generated CSV constitutes a successful migration. [Unknown target write](unknown-write.md) and [worker recovery](worker-recovery.md) govern faults.

## Development and verification

Use actual existing lockfiles and project scripts; restore/build changes only when authorized. To avoid dependency/version drift:
```powershell
dotnet restore Coaequo.slnx --locked-mode
dotnet build Coaequo.slnx --no-restore
dotnet test --project tests/Coaequo.UnitTests/Coaequo.UnitTests.csproj -- --filter-class '*PortableContractTests'
dotnet test --project tests/Coaequo.ArchitectureTests/Coaequo.ArchitectureTests.csproj -- --filter-class '*DependencyBoundaryTests'
dotnet test --project tests/Coaequo.IntegrationTests/Coaequo.IntegrationTests.csproj -- --filter-class '*TargetContractTests'
```
The current Microsoft.Testing.Platform harness uses `--project`/runner arguments following `--`; don't claim executed VS test filters. Targeted class names must exist; an empty filter is no acceptance. Portable eval tests validate the artifact contract and known good/wrong fixture grading, **not** accuracy/cost of actual application/model. Architecture tests check current dependency graph and actual registration behavior, not in-process hostile-code sandboxing or proof of end-to-end approved migration. Run actual integration/authorization/unknown/failure suites and observe target effects and DB states.
```powershell
Push-Location web
npm ci
npm run test:ci
npm run build
Pop-Location
Push-Location tests/browser
npm ci
npx playwright test --project=chromium
Pop-Location
```
Use the actual browser test config and local server prerequisites, isolated test account and pinned browsers. Never expose secrets in screenshots/test traces; no paid network model calls in any S01/PR test. Separate fixture self-check, application tests, smoke, failure rehearsal and measured performance in the evidence report.

## Stop and recover safely

```powershell
docker compose --env-file deploy/.env -f deploy/compose.yaml down
```
Use only after checking the exact local synthetic stack and no other ongoing work; this intentionally avoids `-v`, preserves DB/object/target fixture volumes, and is not an undo of remote effects. Pause applicable run/admission first; interrupted target effects must remain Unknown/owned until proven safe. If startup/migrator fails, inspect scoped sanitized service status and logs with authorized local access; do not dump request bodies/passwords or override roles, remove volumes, reset migrations, edit queue state, manually override target, or remove existing credential files. Do not blindly retry while effects uncertain. See [worker recovery](worker-recovery.md) before restarting changed workers; S09 includes tested compatibility/rollback, not destructive ad-hoc rollback here.

References: [Slice 1 plan](../superpowers/plans/01-durable-learner-migration.md), [production safety](../production-safety-contract.md), [operations](../operations.md), [architecture](../architecture.md).
