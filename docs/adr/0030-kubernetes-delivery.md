# 0030: Compose for people, one Helm chart for clusters

- Status: Accepted provisionally by the developer on 2026-12-27
- Date: 2026-12-27
- Needed in: slice 9

## Context

Most visitors run the project on one machine. Safe restarts and scaling of workers can only be shown in a cluster.

## Decision

- Docker Compose is the main way to try the project.
- One Helm chart installs API, worker, and a job for database migrations. Data services come from outside, with a development setup for kind.
- Workers stop claiming on shutdown, finish or release their batch, and then exit.
- Scale workers by waiting work, starting with a fixed number.

## Advantages

- The first try needs only Docker.
- Killing a pod during a migration is a repeatable test.
- A company connects its own PostgreSQL, storage, and RabbitMQ.

## Trade-offs

| Alternative | What it does better | Why we did not choose it |
| --- | --- | --- |
| Only Compose | Less work | Cannot show restarts, updates, and scaling |
| Plain manifests | Easy to read | Copies for each environment |
| An operator | Automatic operation | Far more than two deployments need |
| Migrations at application start | No additional job | Several instances would start them together |

Costs that we accept:

- Two ways to deploy, both tested.
- Old and new versions run together during an update, so database changes must work with both.

## How we check it

Failure test P30, and an install, update, and rollback in kind.

## Reconsider when

Public hosting is planned. See ADR 0014.

## Retrospective review (2026-12-31; explanatory, not a new decision)

Compose is the reproducible local synthetic entry; one Helm chart is planned packaging for independently operated data services, not an unproven infrastructure platform. Migration-only job makes DDL ordering, credentials and failure explicit rather than concurrent application-start migrations. Rolling restart stops new local claims but cannot recall an admitted remote send.

**Observed:** [S01](../runbooks/slice1-verification.md) local baked Compose, hosted Linux CI readiness and 3/3 actual credentialed synthetic browser smoke; populated 009→010 upgrade preserved fingerprints and backup archives (not restore/DR). No verified Helm, kind, cluster autoscaling, rolling mixed-version compatibility or production deployment.

**Trial:** pinned compatible chart/images/config, external secrets and separate roles; readiness/liveness with degraded broker and old schema, migration failure, pod kill before/after send, bounded drain, rollout/rollback with Unknown effects, tenant-fair backlog/slot limits. Rollback image compatible with applied schema; no destructive schema rollback or automatic external target effect reversal. [0037](0037-release-guardrails.md), [0041](0041-scoped-work-admission.md), [0042](0042-recovery-quarantine.md) remain gates. S09 cluster/recovery NOT RUN. Hosting, autoscale/resources require measured S09 and separate approval.
