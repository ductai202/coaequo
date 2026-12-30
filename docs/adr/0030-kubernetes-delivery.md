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
