# Coaequo

Consult the developer's local-only project instructions before planning or implementing; they remain the source of truth for scope and phases and must not be committed. If missing, ask the developer for them.

## Current phase

Phase 1.4 is complete: the owner approved all 21 screen designs on 2026-12-30. Phase 1.5 planning is complete: on 2026-12-30 the owner approved publication of the ten implementation plans in `docs/superpowers/plans/README.md` as the planning baseline. Slice 1 is next; obtain explicit execution authorization and relevant decision approvals, then review each later slice against actual predecessor evidence. No tasks are implied executed. Proposed ADR extensions and measurement-dependent decisions retain their stated status. `docs/roadmap.md` sets the order of work: durable core first, then AI. Do not write application code until the relevant slice execution is authorized. Keep local mockups and working notes out of commits.

## Rules that are easy to break

- C#/.NET for the backend and AI orchestration. A Python service needs an ADR.
- The LLM never mutates target data and never produces SQL that runs automatically.
- Modular monolith plus background workers; no extra microservices.
- One vertical slice at a time, tests first.
- Never fabricate test, benchmark, or evaluation results.
- Synthetic data only. No proprietary code, private schemas, credentials, or customer records.

## Conventions

- Package versions live in `Directory.Packages.props`; shared build settings in `Directory.Build.props`.
- Record architectural decisions in `docs/adr/`, copied from `0000-template.md`.
- Repository documentation is written in English.
