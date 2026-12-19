# QuantumCore PT

Servidor de Metin2 em C#/.NET 11, fork do [Quantum Core X](https://github.com/MeikelLP/quantum-core-x)
(QCX). O objetivo é o servidor mais estável e justo da cena, feito para jogadores lusófonos:
old-school no conteúdo, moderno na experiência, sem rollbacks, sem dupes e com anti-cheat no servidor.

*Metin2 server emulator in modern C#, fork of Quantum Core X focused on stability, server-side
anti-cheat and Portuguese-speaking players.*

> Metin2 e toda a sua arte, imagens e lore pertencem à [Webzen](http://webzen.com/).
> Este repositório não contém assets nem source do jogo original.

## Estado

Fase 0 (Fundações). O fork está atualizado com o upstream (dez. 2026); build com `-warnaserror`
e 240/240 testes verdes, incluindo os testes com Docker (MySQL, PostgreSQL, Redis).

O que já existe (herdado do QCX): login/auth, seleção de personagem, mapas e spawns, movimento,
combate básico, skills e affects, itens/inventário/equipamento, lojas de NPC, drops, guildas,
quests simples, comandos de GM, métricas (Prometheus/OpenTelemetry), SQLite/MySQL/PostgreSQL,
Redis/Valkey ou cache em memória, Aspire.

O que vem a seguir: núcleo multiplayer sem corridas (uma só thread de simulação, persistência
write-behind), client headless e testes E2E/de carga, depois paridade com o clássico (trocas,
lojas privadas, melhorar itens, armazém, quests, dungeons).

## Roadmap

| Fase | Objetivo | Duração | Estado |
|---|---|---|---|
| 0. Fundações | Merge do upstream verde, CI no fork, client headless, 8 cenários E2E, linha de base de carga | 2 semanas | 🟡 em curso |
| 1. Núcleo multiplayer | Uma só thread de simulação, fila de entrada por ligação, persistência write-behind, validação de movimento. Meta: 500 bots num canal durante 1 h, tick p99 < 20 ms, 0 dupes | 4–6 semanas | ⚪ |
| 2. Paridade com o clássico | Trocas e lojas privadas, melhorar itens e bónus, armazém e amigos, motor de quests, dungeons, guerras de guilda e de reinos, cavalos, pesca e mineração | 8–12 semanas | ⚪ |
| 3. Operação e anti-cheat | Validação de ataque e cooldowns, deteção de bots, painel de GM com auditoria, backups com restauro testado | em paralelo com a 2 | ⚪ |
| 4. Qualidade de vida | Filtro de pickup, procura de lojas, lojas offline, teleporte, wiki no jogo, arenas e torneios, battle pass sem vantagens de combate | 4–6 semanas | ⚪ |
| 5. Lançamento | Beta fechado PT (50–100 jogadores), beta aberto, lançamento | — | ⚪ |

Detalhe, metas e riscos no [ROADMAP.md](docs/plan/ROADMAP.md); tarefas no [BACKLOG.md](docs/plan/BACKLOG.md).

## Plano

- [Roadmap](docs/plan/ROADMAP.md): posicionamento, fases e riscos
- [Backlog](docs/plan/BACKLOG.md): sprints e estado de cada item
- [ADR-001: modelo de execução](docs/plan/ADR-001-modelo-de-execucao.md)
- [Testes headless](docs/plan/TESTES-HEADLESS.md)

## Começar

Requisitos: [.NET SDK 11](https://dotnet.microsoft.com/download) e, para os testes de
integração e o Aspire, Docker.

```bash
cd src
dotnet build QuantumCore.slnx -warnaserror
dotnet test QuantumCore.slnx
dotnet run --project Executables/Single     # auth + game num só processo, cache em memória
dotnet run AppHost/apphost.cs               # Aspire: MySQL + Valkey + auth + game
```

Guias do upstream: [developer](docs/docs/Getting%20Started/developer.md) ·
[user](docs/docs/Getting%20Started/user.md) · [documentação do QCX](https://meikellp.github.io/quantum-core-x/).

## Contribuir

Ver [CONTRIBUTING.md](CONTRIBUTING.md). As regras técnicas do fork (uma só thread no estado do
mundo, nada de I/O no tick, o servidor não confia no client, testes obrigatórios) estão no
[CLAUDE.md](CLAUDE.md). Melhorias ao núcleo são propostas também ao upstream.

## Créditos

- [Quantum Core X](https://github.com/MeikelLP/quantum-core-x) de [MeikelLP](https://github.com/MeikelLP)
  e [contribuidores](https://github.com/MeikelLP/quantum-core-x#contributors), que por sua vez é
  fork do [QuantumCore C#](https://gitlab.com/quantum-core/core-dotnet/)
- Referência: [open-mt2](https://github.com/willianmarquess/open-mt2)

## Licença

[Mozilla Public License 2.0](LICENSE), como o upstream.
