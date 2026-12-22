# Roadmap — QuantumCore PT

Last review: 21 Dec 2026 (differentiation principle; before that, 20 Dec 2026, Sprint 1 statuses; before that, 19 Dec 2026, with the research on upstream and open-mt2). Owner: `producer` (with the `tech-lead` and the `game-designer`).

## 1. Where we are

- The quantum-core-x fork is up to date with upstream and on `main` since 19 Dec 2026 (S0-01, S0-07), with CI
  on every PR (S0-03).
- Load baseline (S0-06, `docs/qa/performance-2026-12-20.md`): 50/100/250 bots without
  disconnections, tick p99 of 27 ms with 250 bots, but the tick **period** goes above 50 ms from
  100 bots. The tick already runs on a dedicated thread (S1-01 step 1); the measurement after that is S1-59.
- Sprint 1 (20 Dec 2026): most of the security and stability fixes are on `main`
  (movement validation, packet limits, items on the ground, session, guilds, shops). Step 2 of
  ADR-001 is done: per-connection inbox and handlers in the tick (S1-60) and write-behind (S1-03). S1-01 is only
  waiting for the real run of 250 bots for 30 min (S1-59).
- What already exists: login/auth, character selection, maps and spawns, movement, basic combat,
  skills and affects, items/inventory/equipment, NPC shops, drops and pickup, party, whisper,
  guilds, PvP by command, simple quests, GM commands, metrics (Prometheus/OpenTelemetry),
  SQLite/MySQL/PostgreSQL, Redis/Valkey or in-memory cache, Aspire.
- The main problem: the server is **not ready for real multiplayer** (races between the
  network and the tick, blocking I/O in the tick, unnecessary work per tick). See ADR-001.

## 2. Who we compete against

**Official Metin2 (Gameforge).** Still active: the Tyranny of Aamon expansion (November 2025)
brought the Moonshadow Vale region, two dungeons and new equipment; there are "boosted" servers,
temporary servers with a battle pass, auto-hunt and the 20th anniversary in January 2027.
Weak points that players keep pointing out: **cheating and bots without a response**, the perception
of pay-to-win (Gameforge itself describes the game as between "pay-for-convenience" and
"slightly P2W") and little room for small communities like the Portuguese one.

**Top private servers.** They sell on quality of life and on "no pay-to-win": switchbot,
shop search, offline shops, pickup filter, teleport panel, in-game wiki, biologist with
timer, special inventory and large stacks, battle pass, 1v1/5v5 arenas and tournaments.
Weak points: instability, rollbacks, non-transparent staff, servers that close after
months and weak anti-cheat (most run the same old C++ source).

**Other open emulators** (research of 19 Dec 2026):

- **Quantum Core X (upstream).** Roadmap in [issue #98](https://github.com/MeikelLP/quantum-core-x/issues/98):
  v0.2 Lua quests, v0.3 metins/pets/mounts, v0.4 social (friends, groups, private shops,
  storage), v0.5 horses and polymorph, v1.0 dungeons and channel switch. Slow human work
  (almost only dependency updates) and few external PRs accepted. The races between network
  and tick are diagnosed (#385, #399, #400, #363) but unresolved: the maintainer wants
  domain first and performance later (#401). Our ADR-001 solves exactly this.
- **[open-mt2](https://github.com/willianmarquess/open-mt2)** (Node.js/TypeScript, GPL-3.0).
  A single thread with a 20 Hz tick, packets in series per connection; it already has private shops, horses and
  metins. Stopped since Aug 2026. What we take from it: security tests as integration tests
  (S0-08), the receive buffer limit (S1-06) and the audit of formulas against the original (S2-05).

## 3. How we win (positioning)

1. **The most stable and fair server in the scene:** zero rollbacks, zero dupes, real server-side
   anti-cheat, public uptime and ban metrics.
2. **Made for Portuguese speakers:** native PT-PT and PT-BR, event schedules for Portugal and Brazil,
   staff and Discord in Portuguese.
3. **Old-school in content, modern in experience:** classic progression and demanding PvP,
   with the quality of life that players already expect.
4. **A shop without power:** only cosmetics and convenience that does not affect combat.
5. **Our own, open engine:** it can be changed quickly, without depending on leaked, fragile C++ sources.

**Differentiation principle (decision of the project owner).** This version is improved and modern. Each spec of a classic system says what stays the same and what we do better. The improvements are also technical (speed, security, stability). A performance claim needs measured numbers. The pace of combat and progression does not change without a decision from the owner.

## 4. Phases

### Phase 0 — Foundations (2 weeks)
- Upstream merge building, tests green, CI active on the fork.
- Headless client + first 8 E2E scenarios (`HEADLESS-TESTS.md`).
- Load test with a baseline measured before touching the core.

### Phase 1 — Multiplayer core (4 to 6 weeks)
ADR-001 steps 1–5. **Exit targets:**
| Metric | Target |
|---|---|
| Concurrent bots on one channel, 1 h | 500 without unexpected disconnections |
| Tick p99 with 500 bots | < 20 ms (at 25 Hz there are 40 ms of budget) |
| Allocations per tick in steady state | ~0 on the hot path |
| Item loss/duplication in 10,000 random operations | 0 |
| Channel startup time | < 10 s |

### Phase 2 — Parity with classic Metin2 (8 to 12 weeks)
What is missing compared to the classic game, by priority (the `game-designer` specifies, the `gameplay-engineer` implements):
1. Trades between players and private shops (transactional, with audit)
2. Item upgrading (+0 to +9, blacksmith, scrolls) and changing/adding bonuses
3. Storage and friends list (messenger)
4. Quest engine compatible with the client (main quests, biologist, daily quests)
5. Dungeons/instances: Demon Tower, Exile Caves, Dragon Island (Beran-Setaou)
6. Guild wars, kingdom wars, OX and happy hour events
7. Horses and mounts, fishing and mining
8. Systems of the next era, if the design asks for them: sashes, costumes, Dragon Soul stones

### Phase 3 — Operation and anti-cheat (in parallel with Phase 2)
- Validation of movement, range, cadence and cooldowns; detection of bot patterns.
- GM panel (web) with audit logs, bans, search for items and players.
- Daily backups with a tested restore; alerts; deploy with notice and a short window.

### Phase 4 — Competitive quality of life (4 to 6 weeks)
Pickup filter, inventory sorting, shop search, offline shops, teleport panel,
server-side switchbot (with limits), in-game wiki, biologist timer, fast
channel switch, 1v1/5v5 arenas and weekly tournaments, battle pass without combat advantages.

### Phase 5 — Launch
Closed PT beta (50–100 players) → open beta → launch with an opening event.

## 5. Risks

| Risk | Impact | Mitigation |
|---|---|---|
| **Intellectual property.** Metin2 and all its assets belong to Webzen; Gameforge has already had private servers shut down (e.g. Rubinum, July 2019). | Server shutdown | I am not a lawyer: it is worth talking to one before launch. On the technical side: no assets or leaked source in the repo, an engine generic enough to run original content in the future. |
| MPL-2.0 license of quantum-core-x | Obligation to publish changes to MPL files if we distribute the server | Keep the fork public, contribute upstream |
| Divergence from upstream | Merges getting more and more expensive | Monthly merge; propose the core improvements to upstream (S1-07, starting with ADR-001 in issues #385/#399) |
| A team of one person + agents | Pace and review | Small sprints, everything tested automatically, `code-reviewer` mandatory |
| Old client with limitations | Blocked features | `client-engineer` maps what the client supports before each spec |
