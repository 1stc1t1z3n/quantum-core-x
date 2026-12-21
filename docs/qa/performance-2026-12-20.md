# Performance — baseline with 50/100/250 bots (S0-06)

Date: 20 Dec 2026 · Author: `qa-performance` · Code: `main` at `1fa16f4a` + this PR (tool and `TickDuration` histogram); partial repeat at `241b82db`

It is the reference for S1-01 (input queue and handlers inside the tick) and for the next steps of
ADR-001. The numbers are from **an empty map** (no monsters or NPCs: the client's protos and maps are not
in the repo) with **all bots in the same place**, that is, each bot sees all the others (worst case of broadcast).

## Machine

| | |
|---|---|
| CPU | AMD Ryzen AI 9 365 (10 cores, 20 threads) |
| Memory | 31 GB |
| OS | Windows 11 Pro 10.0.26300 |
| .NET | SDK 11.0.101, runtime 11.0.1, Release build, Server GC (like `Single`, which uses the Web SDK) |
| Network | loopback (bots and server on the same machine, in separate processes) |

## How to repeat

From `src/`:

```bash
dotnet build Tools/QuantumCore.LoadTest -c Release
dotnet run -c Release --no-build --project Tools/QuantumCore.LoadTest -- --bots 50  --minutes 5 --concurrent-logins 1
dotnet run -c Release --no-build --project Tools/QuantumCore.LoadTest -- --bots 100 --minutes 5 --concurrent-logins 1
dotnet run -c Release --no-build --project Tools/QuantumCore.LoadTest -- --bots 250 --minutes 5 --concurrent-logins 1
```

What the tool does (`src/Tools/QuantumCore.LoadTest`):

- Without `--host`, it starts `Single` in a **child process** (`QuantumCore.LoadTest serve`), like the E2E
  server: `Development`, SQLite in a temporary folder, in-memory cache, free ports, empty map `metin2_map_a1`.
  It creates the accounts `lt0..ltN-1` through `IAccountManager`, like the E2E. A separate process so that the bots
  (and their `PacketLog`, which still grows without limit: S0-11) do not share the server's GC and CPU.
- Ramp: one login every `1/--ramp` s (10/s by default); `--concurrent-logins 1` puts them in a queue (see
  "what broke first"). The login time counts from the start of the login to `SkillLevels` (player in the world),
  without the wait in the queue.
- Steady state: each bot sends a `CharacterMove` (MOVE) to a random point within ±1000 of the spawn every 0.5–1.5 s
  and a normal chat every 10 s, waiting for the echo (`ChatManager.Talk` also sends it to the author): this is the
  **chat round trip** and it serves as a check that the connection is still alive. At the end, one more round trip
  per bot to catch connections closed by the server. Random with a fixed seed per bot: the same walk in
  every run.
- Server: a `MeterListener` on the meter `QuantumCore:Game` reads the new histogram **`TickDuration`** (time of the
  updates of one tick, without the sleep) and measures the **tick period** (time between two ticks that updated;
  target 10 ms at 100 Hz). Also CPU, GC and allocation of the server process, and the warnings/errors of the logs
  grouped, with the first stack of each group. Two windows: `ramp` (logins) and `steady` (walking and talking).
- With `--host`/`--port`/`--game-port` it connects to an external server (the accounts have to exist;
  `QuantumCore.LoadTest serve --bots N` creates them and listens on `Single`'s ports). In this mode there are no
  server metrics: use `dotnet-counters monitor -n QuantumCore.Single --counters QuantumCore:Game`.

## Results

Steady state of 5 min, `--concurrent-logins 1`, ramp 10/s, move 1000 ms, chat 10,000 ms. Times in ms.

| | 50 bots | 100 bots | 250 bots |
|---|---|---|---|
| In the game / disconnected / errors in the bots | 50 / 0 / 0 | 100 / 0 / 0 | 250 / 0 / 0 |
| Errors on the server (Error log) | 0 | 0 | 0 |
| **Tick p50 / p95 / p99 / max** | 0.02 / 0.18 / **0.57** / 19.4 | 0.11 / 0.54 / **1.48** / 92.4 | 0.63 / 4.73 / **27.3** / 212 |
| Tick period p50 / p95 / p99 / max | 15.2 / 29.0 / 42.8 / 1224 | 14.8 / 35.3 / 56.2 / 927 | 12.1 / 49.7 / 100.5 / 1461 |
| Periods > 50 ms (out of ~20,000–25,000) | 89 | 258 | 848 |
| "Server is running slow" (delay > 500 ms) | 1 | 5 | 5 |
| Chat round trip p50 / p95 / p99 / max | 17 / 44 / 69 / 3487 | 21 / 79 / 206 / 1496 | 40 / 283 / 826 / 3677 |
| Server CPU (% of one core) | 13 % | 36 % | 154 % |
| GC gen0/1/2 (total pause) | 49/42/9 (375 ms) | 103/54/2 (273 ms) | 167/29/20 (2086 ms) |
| Server allocation | 0.7 MB/s | 1.4 MB/s | 3.5 MB/s |
| Server max memory | 165 MB | 169 MB | 172 MB |
| Login to the world p50 / p95 / max (ramp) | 404 / 682 / 2779 | 709 / 1451 / 3551 | 560 / 981 / 3534 |
| Tick p99 in the ramp | 0.30 | 0.48 | 0.84 |
| Moves sent | 14,538 | 29,258 | 71,467 |

Full output of each run: "Detail" block at the end.

**Repeat** (same commands, `main` at `241b82db`, machine shared with other builds running; the 250 one
was interrupted on request and is still to be done):

| | 50 bots | 100 bots |
|---|---|---|
| In the game / disconnected / errors | 50 / 0 / 0 | 100 / 0 / 0 |
| Tick p50 / p95 / p99 / max | 0.02 / 0.29 / 0.92 / 16.5 | 0.11 / 0.68 / 1.78 / 157 |
| Tick period p99 / max, > 50 ms | 45.4 / 675, 123 | 79.6 / 809, 692 |
| Chat round trip p50 / p95 / p99 | 21 / 58 / 109 | 28 / 111 / 289 |
| CPU / GC gen0/1/2 (pause) | 14 % / 104/69/2 (314 ms) | 31 % / 107/76/2 (650 ms) |

The order of magnitude repeats; the tick period and the chat round trip vary a lot with the background load
of the machine (other sessions compiling), the tick itself less. To compare with S1-01, run before and after
in the same session, with the machine quiet.

## What broke first

1. **Simultaneous logins** (without `--concurrent-logins`, the behavior of real clients). With 50 bots at
   10/s, two runs, two different blow-ups; neither brings the process down, but the logins fail:
   - **`InMemoryRedisStore` is not thread-safe.** It is a plain `Dictionary` written by the threads of the
     auth and game connections at the same time; it gets corrupted and from then on all writes blow up:
     **0/50 got in** (43 on the auth, 7 on the game). It only affects `Single` (and the E2E), not the stack with Valkey.
     ```
     System.IndexOutOfRangeException: Index was outside the bounds of the array.
        at System.Collections.Generic.Dictionary`2.TryInsert(...)
        at QuantumCore.Caching.InMemory.InMemoryRedisStore.SetAsync(String key, Object item) in Data/Core.Caching/InMemory/InMemoryRedisStore.cs:line 46
        at QuantumCore.Auth.PacketHandlers.LoginRequestHandler.ExecuteAsync(...) in Libraries/Auth.Server/PacketHandlers/LoginRequestHandler.cs:line 114
     (in the game: ... SetAsync ← Game.Caching.CachePlayerRepository.SetTempEmpireAsync ← EmpireHandler.ExecuteAsync:line 44)
     ```
   - **`World._players` corrupted by two `EnterGame` at the same time** (the race of ADR-001): 49/50
     got in, one was disconnected.
     ```
     System.InvalidOperationException: Operations that change non-concurrent collections must have exclusive access. [...]
        at System.Collections.Generic.Dictionary`2.TryInsert(...)
        at QuantumCore.Game.World.World.AddPlayer(IPlayerEntity e) in Libraries/Game.Server/World/World.cs:line 341
        at QuantumCore.Game.World.World.SpawnEntity(IEntity e) in Libraries/Game.Server/World/World.cs:line 306
        at QuantumCore.Game.PacketHandlers.Loading.EnterGameHandler.ExecuteAsync(...) in Libraries/Game.Server/PacketHandlers/Loading/EnterGameHandler.cs:line 47
     ```
     In the same place, `World.GenerateVid` (`++_vid`) is not atomic either: two spawns at the same time can
     end up with the same VID.

   That is why the baseline uses `--concurrent-logins 1` (one login at a time, like the E2E `CharacterLoadLock`).
   With that: zero errors and zero disconnects in the three loads.
2. **The tick period**, not the tick: already with 50 bots there are periods of more than 1 s in which the tick does not run
   (max 1224 ms), although the tick's work is < 1 ms at p99 and the GC pauses add up to 375 ms in 5 min.
   The tick sleeps with `Task.Delay` and depends on the thread pool and the timer queue, which it shares with the send threads
   of each connection (`Connection.SendPacketsWhenAvailableAsync` wakes up with `Task.Delay(1)`, ~64 times
   per second per connection on Windows, and does one flush per packet) and with the handlers. On Windows `Task.Delay`
   of ~10 ms sleeps ~15.6 ms, so the p50 of the period is ~15 ms and not 10 ms.
3. **The tick itself from 250 bots:** p99 27 ms and max 212 ms, with 154 % CPU and 2 s of GC pauses.
   The ROADMAP target is **tick p99 < 20 ms with 500 bots**; with 250 in one place it is already above.

Answers to the questions for S1-01:

- **At what load does the tick p99 go past 50 ms?** At none of the three (27 ms with 250). What goes past 50 ms is the
  **period** of the tick: p99 56 ms with 100 bots and 100 ms with 250; the **max** of the tick goes past 50 ms with 100
  (92 ms).
- **Race errors:** only with simultaneous logins (above); in steady state (walking and talking) zero exceptions in
  115,000 moves and 11,000 chats, even though `CharacterMoveHandler` and `ChatManager.Talk` walk
  `NearbyEntities` outside the tick. On a map without monsters or spawns/despawns the neighborhood barely changes after
  the ramp, so the race exists but does not fire here.

## Observations for S1-01 and later

- The handlers still run on the connection threads, so today's `TickDuration` **does not include** the cost
  of the packets. After S1-01 the tick will grow (it will include the handlers), but the chat round trip
  should stay tied to the tick (≤ 1 period + the send). Compare the two lines: `TickDuration` and chat round
  trip; S1-01 should be able to run with `--concurrent-logins 0` (no limit) without errors.
- The chat round trip with 250 bots (p95 283 ms, p99 826 ms) is dominated by the send: each move is
  broadcast to the other 249, ~62,000 packets/s going out, one `WriteAsync` + `FlushAsync` per packet. This is step 3
  of ADR-001 (batched send per tick).
- Gen2 growing with the load (9 → 20 collections, 375 → 2086 ms of pause) with only 3.5 MB/s of allocation: a
  `dotnet-trace` with 250 bots is worth it before step 3.
- Login: 0.4–0.7 s at p50 with one at a time; most of it is the BCrypt check of the auth (in `Single` it runs
  in the same process as the game). Logins do not weigh on the tick (p99 < 1 ms in the ramp).
- Limits of this baseline: shared development machine (uncontrolled background load); no monsters/AI (there is no map data in the repo), no combat, bots and server on the
  same machine, and the bots' `PacketLog` grows without limit (S0-11; with 250 bots it is ~60,000 entries per second in the bots' process,
  which can delay the measurements on the bots' side — login and chat —, not those of the server).

## Proposed items

- `InMemoryRedisStore` not thread-safe: it already has a fix in PR #42 (S1-45). After the merge, the run without
  `--concurrent-logins` stops failing here.
- **New:** `World.AddPlayer`/`_players` and `World.GenerateVid` called by `EnterGameHandler` outside the tick:
  two `EnterGame` at the same time corrupt the dictionary and can repeat VIDs. The `producer` creates the item; suggested
  owner `server-core-engineer`, solved with S1-01. Until then, the baseline runs with
  `--concurrent-logins 1`.
- The repeat of 250 bots with the new `main` waits until the machine is attended (it is ~9 min of high
  CPU).

## Detail

<details>
<summary>Tool output (50, 100, 250 and 50 with simultaneous logins)</summary>

```
### 50 bots, 5 min (ramp 10/s, concurrent logins 1, step 1000 ms, chat 10000 ms)
- In the game: 50/50 (ramp of 25.2 s); disconnected during the load: 0
- Login to the world (ms, p50/p95/p99/max): 403.78 / 682.16 / 2778.82 / 2778.82
- Chat round trip (ms, p50/p95/p99/max, n=1417): 17.19 / 44.36 / 68.96 / 3487.39
- Moves sent: 14538
- Server, ramp (25 s): tick (ms, p50/p95/p99/max) 0.02 / 0.09 / 0.30 / 6.86; tick period 15.23 / 16.70 / 20.48 / 38.69, 0 over 50 ms; CPU 120% of one core; GC 2/0/0 (pause 44 ms); allocation 1.7 MB/s
- Server, steady (300 s): tick (ms, p50/p95/p99/max) 0.02 / 0.18 / 0.57 / 19.41; tick period 15.23 / 28.97 / 42.81 / 1223.63, 89 over 50 ms; CPU 13% of one core; GC 49/42/9 (pause 375 ms); allocation 0.7 MB/s
- Server at the end: 50 connections, 50 players; memory max. 165 MB; warnings 751, errors 0, "running slow" 1
- Errors in the bots: 0

### 100 bots, 5 min (ramp 10/s, concurrent logins 1, step 1000 ms, chat 10000 ms)
- In the game: 100/100 (ramp of 81.6 s); disconnected during the load: 0
- Login to the world (ms, p50/p95/p99/max): 709.07 / 1451.12 / 2146.96 / 3550.72
- Chat round trip (ms, p50/p95/p99/max, n=2837): 21.49 / 79.14 / 206.22 / 1495.72
- Moves sent: 29258
- Server, ramp (82 s): tick (ms, p50/p95/p99/max) 0.02 / 0.14 / 0.48 / 9.36; tick period 15.67 / 30.93 / 45.10 / 1526.11, 30 over 50 ms; CPU 63% of one core; GC 27/20/9 (pause 227 ms); allocation 1.4 MB/s
- Server, steady (300 s): tick (ms, p50/p95/p99/max) 0.11 / 0.54 / 1.48 / 92.38; tick period 14.82 / 35.33 / 56.23 / 926.90, 258 over 50 ms; CPU 36% of one core; GC 103/54/2 (pause 273 ms); allocation 1.4 MB/s
- Server at the end: 100 connections, 100 players; memory max. 169 MB; warnings 1505, errors 0, "running slow" 5
- Errors in the bots: 0

### 250 bots, 5 min (ramp 10/s, concurrent logins 1, step 1000 ms, chat 10000 ms)
- In the game: 250/250 (ramp of 154.4 s); disconnected during the load: 0
- Login to the world (ms, p50/p95/p99/max): 560.31 / 981.26 / 1406.25 / 3534.39
- Chat round trip (ms, p50/p95/p99/max, n=7086): 39.52 / 282.96 / 826.22 / 3676.88
- Moves sent: 71467
- Server, ramp (154 s): tick (ms, p50/p95/p99/max) 0.03 / 0.18 / 0.84 / 9.91; tick period 15.26 / 28.77 / 43.32 / 985.61, 45 over 50 ms; CPU 60% of one core; GC 45/27/13 (pause 659 ms); allocation 2.7 MB/s
- Server, steady (301 s): tick (ms, p50/p95/p99/max) 0.63 / 4.73 / 27.32 / 212.33; tick period 12.08 / 49.67 / 100.45 / 1461.28, 848 over 50 ms; CPU 154% of one core; GC 167/29/20 (pause 2086 ms); allocation 3.5 MB/s
- Server at the end: 250 connections, 250 players; memory max. 172 MB; warnings 3755, errors 0, "running slow" 5
- Errors in the bots: 0

### 50 bots, 0.2 min (ramp 10/s, concurrent logins no limit, step 1000 ms, chat 10000 ms)
- In the game: 49/50 (ramp of 6.2 s); disconnected during the load: 0
- Server at the end: 49 connections, 49 players; warnings 750, errors 1, "running slow" 0
  - 1× `Error QuantumCore.Game.GameServer: Failed to execute packet handler [InvalidOperationException: Operations that change non-concurrent collections must have excl`
- Errors in the bots:
  - 1× `login: IOException: Connection game is closed`

### 50 bots, 0.5 min (ramp 10/s, concurrent logins no limit) — earlier run
- In the game: 0/50
- Server at the end: 0 connections, 0 players; errors 50
  - 43× `Error QuantumCore.Auth.AuthServer: Failed to execute packet handler [IndexOutOfRangeException: Index was outside the bounds of the array.]`
  - 7× `Error QuantumCore.Game.GameServer: Failed to execute packet handler [IndexOutOfRangeException: Index was outside the bounds of the array.]`
- Errors in the bots:
  - 43× `login: IOException: Connection auth is closed`
  - 7× `login: IOException: Connection game is closed`
```

The warnings are always the same 15 per login ("Point X is not implemented on player").

</details>
