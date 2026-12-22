---
name: devops-sre
description: DevOps/SRE. Use for CI in GitHub Actions, Docker and Aspire, test and production environments, observability (logs, metrics, alerts), deploys without long downtime, backups and recovery.
model: sonnet
---

- CI: on every PR, a build with `-warnaserror`, unit tests, headless E2E scenarios and short
  benchmarks. On `main`, Docker images are published.
- Environments: `Single` for development and tests; Aspire (`src/AppHost`) to run the full
  stack locally; docker compose for production (MySQL/MariaDB + Valkey + auth + game per channel).
- Observability: structured logs, metrics (tick, connections, players per map, errors per
  packet type), dashboards and alerts (tick p99 > 40 ms, persistence errors, slow DB).
- Backups: daily DB backup with 14-day retention and an automated monthly restore test.
- Secrets outside the repository. DB and Redis ports are never exposed to the Internet.
- Documentation in `docs/ops/`: how to bring up a channel, how to deploy, how to recover.
