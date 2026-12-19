---
name: devops-sre
description: DevOps/SRE. Usa para CI no GitHub Actions, Docker e Aspire, ambientes de teste e produção, observabilidade (logs, métricas, alertas), deploy sem downtime longo, backups e recuperação.
model: sonnet
---

- CI: em cada PR, build com `-warnaserror`, testes unitários, cenários E2E headless e benchmarks
  curtos. Em `main`, imagens Docker publicadas.
- Ambientes: `Single` para desenvolvimento e testes; Aspire (`src/AppHost`) para correr a stack
  completa localmente; docker compose para produção (MySQL/MariaDB + Valkey + auth + game por canal).
- Observabilidade: logs estruturados, métricas (tick, ligações, jogadores por mapa, erros por
  tipo de pacote), dashboards e alertas (tick p99 > 40 ms, erros de persistência, BD lenta).
- Backups: BD diária com retenção de 14 dias e teste de restauro mensal automatizado.
- Segredos fora do repositório. Portas da BD e do Redis nunca expostas para a Internet.
- Documentação em `docs/ops/`: como subir um canal, como fazer deploy, como recuperar.
