# QuantumCore (Hélder's fork) — instructions for Claude Code

A Metin2 server in C#/.NET, a fork of MeikelLP/quantum-core-x. The goal is a server
for private servers that is **faster, more stable and easier to maintain**
than the C++ servers derived from the original source, focused on Portuguese-speaking players,
an old-school feel and demanding PvP.

Read first: `docs/plan/ROADMAP.md`, `docs/plan/BACKLOG.md`, `docs/plan/ADR-001-execution-model.md`
and `docs/plan/HEADLESS-TESTS.md`.

## Commands

Everything runs from `src/` (the SDK comes from `src/global.json`, currently .NET 11):

```bash
dotnet build QuantumCore.slnx -warnaserror      # build; new warnings do not get in
dotnet test --solution QuantumCore.slnx         # unit tests (Microsoft.Testing.Platform)
dotnet run --project Executables/Single         # auth+game in one process, in-memory cache
dotnet run AppHost/apphost.cs                   # Aspire: MySQL + Valkey + auth + game
```

If `dotnet test --solution` is not accepted by the SDK version, use `dotnet test QuantumCore.slnx`.

## Technical rules (non-negotiable)

1. **Only one thread touches the world state.** Maps, entities, inventories, HP, affects and
   party/guild in memory are only changed inside the tick. The network connections only
   read packets and put them in a queue; the tick drains the queue. See ADR-001.
2. **No `.Wait()`, `.Result`, `GetAwaiter().GetResult()` or I/O inside the tick.**
   Persistence and Redis go to a background write queue (write-behind).
3. **The server does not trust the client.** Position, speed, attack range, cooldowns,
   item quantities and prices are validated on the server.
4. **Compatibility with the original client:** any change to a packet requires a byte-for-byte
   serialization test in `Tests/Core.Tests` and a note in the PR with the matching C++ struct
   (`TPacketGC...`/`TPacketCG...`).
5. **No allocations on the hot path** (tick, broadcast, serialization): use pools, `Span`,
   reused buffers. The benchmarks in `Game.Benchmarks` must not regress by more than 5 %.
6. **Mandatory tests:** each bug fix comes with a test that failed before; each
   game feature comes with a headless E2E scenario (`docs/plan/HEADLESS-TESTS.md`).
7. **Upstream style:** `Async` suffix on asynchronous methods, `ArgumentNullException.ThrowIfNull`
   on public APIs, packets in `src/Libraries/QuantumCore.Protocol/Packets` (namespace `QuantumCore.API.Packets`),
   send helpers in `CorePluginAPI/Extensions/PlayerExtensions.cs`.
8. **Logs:** no `JsonSerializer.Serialize` or expensive formatting in logs without
   `logger.IsEnabled(...)`. Never log passwords, tokens or keys.
9. **License:** the code is MPL-2.0. Modified MPL files stay MPL. Do not copy
   code from the leaked C++ Metin2 source or client assets into the repo.

## Workflow

- Branches: `feat/...`, `fix/...`, `perf/...`, `test/...`, `docs/...`. Never commit directly to `main`.
- Each PR: description of the problem, solution, how it was tested, performance impact.
- **Who does what on each backlog item:**
  1. The **owner** of the item ("Owner" column of the BACKLOG) works on their own branch, makes the commits
     (with the line `Agent: <role>` in the message) and opens the PR to `main`. They do not merge.
  2. The `code-reviewer` reviews the PR; the `security-engineer` too, if it touches packets, items,
     authentication or commands. The "blocks" and "must fix" findings go back to the owner.
  3. The `tech-lead` approves and merges (merge commit) when the review has nothing to block
     and CI is green (or the PR has no applicable checks). Since the PR comes from the same
     GitHub account, the approval is left in a review comment ("Approved by the tech-lead"), not in a formal
     approval.
  4. The owner does not touch `docs/plan/BACKLOG.md` in code PRs; they state the item and the status in the
     PR description. The `producer` updates the statuses in a batch in a `docs/...` PR after the merges.
- A PR that breaks the plugin API adds an entry to `docs/plugins/QUEBRAS-API.md`.
- Before saying something is done: warning-free build, green tests and, if it touches gameplay
  or network, the matching E2E scenario passing (`/verify`).
- Keep upstream close: `git fetch upstream && git merge upstream/main` once a
  month; large changes that make sense for everyone are proposed there as a PR.

## Load and network when the user is away

- Medium load: builds with `-m:4`; no local load tests.
- Nothing that asks for UAC (privilege elevation).
- Nothing that listens outside `127.0.0.1`.
- Do not run the full suite: only the PR's classes, with `--filter`; the full suite is left to CI.
- Merge `origin/main` before building or running tests (a worktree with `origin/main` + the branch).

## The team (subagents in `.claude/agents/`)

| Agent | Responsibility |
|---|---|
| `tech-lead` | Architecture, task splitting, decisions (ADRs), final integration |
| `producer` | Roadmap, backlog, sprints, project status |
| `game-designer` | System design and feature specs (numbers: `balance-designer`; quests: `quest-designer`) |
| `server-core-engineer` | Game loop, thread model, networking, sectree, core performance |
| `protocol-engineer` | Packets, client compatibility, headless client library |
| `gameplay-engineer` | Combat, skills, items, quests, NPCs, dungeons, PvP |
| `persistence-engineer` | EF Core, MySQL, Redis/Valkey, migrations, write-behind |
| `client-engineer` | Client (private workspace `quantum-core-x-client`): C++/Python code, build, integration |
| `security-engineer` | Server-side anti-cheat, validation, exploits, rate limiting |
| `qa-automation` | Headless bots, E2E scenarios, regression, bug reports |
| `qa-performance` | Load tests, benchmarks, profiling, performance targets |
| `devops-sre` | CI, Docker/Aspire, observability, deploy, backups |
| `code-reviewer` | PR review against these rules (read-only) |
| `tech-scout` | Researches technologies for the server and the client and recommends (research only; reports in `docs/research/`) |
| `balance-designer` | Game loop, XP curve, economy, PvP/PvE balance in numbers and simulations (`docs/design/`, `tools/analysis/`) |
| `art-director` | Client graphic work: UI/UX, 3D models, animations, textures, effects, packs (only in the client's private workspace) |
| `quest-designer` | Quest chains, PT-PT dialogues, daily/weekly quests, events (specs in `docs/design/missoes/`) |

The `tech-lead` coordinates: receives the request, consults the `producer`/`game-designer` when it is a
feature, distributes it to the engineers, and at the end runs it through the `code-reviewer` and the
`qa-automation`. Useful commands: `/sprint`, `/verify`, `/review`.
