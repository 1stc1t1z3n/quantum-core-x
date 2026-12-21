# QuantumCore PT

Metin2 server in C#/.NET 11, a fork of [Quantum Core X](https://github.com/MeikelLP/quantum-core-x)
(QCX). The goal is the most stable and fair server in the scene, made for Portuguese-speaking players:
old-school in content, modern in experience, no rollbacks, no dupes and with server-side anti-cheat.

*Metin2 server emulator in modern C#, fork of Quantum Core X focused on stability, server-side
anti-cheat and Portuguese-speaking players.*

> Metin2 and all its art, images and lore belong to [Webzen](http://webzen.com/).
> This repository contains no assets and no source code of the original game.

## Status

Phase 0 (Foundations). The fork is up to date with upstream (Dec 2026); the build passes with `-warnaserror`
and 240/240 tests are green, including the tests that use Docker (MySQL, PostgreSQL, Redis).

What already exists (inherited from QCX): login/auth, character selection, maps and spawns, movement,
basic combat, skills and affects, items/inventory/equipment, NPC shops, drops, guilds,
simple quests, GM commands, metrics (Prometheus/OpenTelemetry), SQLite/MySQL/PostgreSQL,
Redis/Valkey or in-memory cache, Aspire.

What comes next: a multiplayer core without races (a single simulation thread, write-behind
persistence), a headless client and E2E/load tests, then parity with the classic game (trades,
private shops, item upgrading, storage, quests, dungeons).

## Roadmap

| Phase | Goal | Duration | Status |
|---|---|---|---|
| 0. Foundations | Green upstream merge, CI on the fork, headless client, 8 E2E scenarios, load baseline | 2 weeks | 🟡 in progress |
| 1. Multiplayer core | A single simulation thread, per-connection input queue, write-behind persistence, movement validation. Target: 500 bots on one channel for 1 h, tick p99 < 20 ms, 0 dupes | 4–6 weeks | ⚪ |
| 2. Parity with the classic game | Trades and private shops, item upgrading and bonuses, storage and friends, quest engine, dungeons, guild and kingdom wars, horses, fishing and mining | 8–12 weeks | ⚪ |
| 3. Operation and anti-cheat | Attack validation and cooldowns, bot detection, GM panel with audit, backups with tested restore | in parallel with phase 2 | ⚪ |
| 4. Quality of life | Pickup filter, shop search, offline shops, teleport, in-game wiki, arenas and tournaments, battle pass without combat advantages | 4–6 weeks | ⚪ |
| 5. Launch | Closed PT beta (50–100 players), open beta, launch | — | ⚪ |

Details, targets and risks are in [ROADMAP.md](docs/plan/ROADMAP.md); tasks are in [BACKLOG.md](docs/plan/BACKLOG.md).

## Plan

- [Roadmap](docs/plan/ROADMAP.md): positioning, phases and risks
- [Backlog](docs/plan/BACKLOG.md): sprints and the status of each item
- [ADR-001: execution model](docs/plan/ADR-001-execution-model.md)
- [Headless tests](docs/plan/HEADLESS-TESTS.md)

## Getting started

Requirements: [.NET SDK 11](https://dotnet.microsoft.com/download) and, for the integration
tests and Aspire, Docker.

```bash
cd src
dotnet build QuantumCore.slnx -warnaserror
dotnet test QuantumCore.slnx
dotnet run --project Executables/Single     # auth + game in one process, in-memory cache
dotnet run AppHost/apphost.cs               # Aspire: MySQL + Valkey + auth + game
```

Upstream guides: [developer](docs/docs/Getting%20Started/developer.md) ·
[user](docs/docs/Getting%20Started/user.md) · [QCX documentation](https://meikellp.github.io/quantum-core-x/).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). The fork's technical rules (a single thread for the world
state, no I/O in the tick, the server does not trust the client, mandatory tests) are in
[CLAUDE.md](CLAUDE.md). Improvements to the core are also proposed to upstream.

## Credits

- [Quantum Core X](https://github.com/MeikelLP/quantum-core-x) by [MeikelLP](https://github.com/MeikelLP)
  and [contributors](https://github.com/MeikelLP/quantum-core-x#contributors), which is in turn a
  fork of [QuantumCore C#](https://gitlab.com/quantum-core/core-dotnet/)
- Reference: [open-mt2](https://github.com/willianmarquess/open-mt2)

## License

[Mozilla Public License 2.0](LICENSE), same as upstream.
