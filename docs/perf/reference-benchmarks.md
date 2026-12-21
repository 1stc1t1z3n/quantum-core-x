# Benchmarks: reference results

Reference for rule 5 of `CLAUDE.md`: the benchmarks must not regress by more than 5 %. Always compare on the same machine and with the same job. Between different machines, only the ratios count.

## Run

| | |
|---|---|
| Date | 2026-12-20 |
| Code | commit `e1560789` (branch `perf/S1-82-alocacoes-tick`), on top of `main` `b23ea80e` (S1-82: the benchmark's server and connections stop being NSubstitute substitutes) |
| Machine | AMD Ryzen AI 9 365 (10 cores / 20 threads), 32 GB of RAM (31 GB visible), Windows 11 |
| Runtime | .NET SDK 11.0.101, .NET 11.0.1 X64 RyuJIT x86-64-v4 |
| BenchmarkDotNet | 0.15.8, `Job=ShortRun` (3 warmup iterations + 3 measured), `InProcessEmitToolchain` |

To run, from `src/`:

```bash
dotnet run --project Game.Benchmarks -c Release -- --job short --filter "*"
```

`ShortRun` gives wide error margins (see the `Error` column). To compare against the 5 % rule, run the affected benchmark with `--job medium` before and after the change.

## What each benchmark covers

- `WorldUpdateBenchmark.World_Tick`: one tick of `World.Update`, which calls `Map.Update` (spawns, mob AI and movement, entity updates). With players among the mobs, it also covers the broadcast of movements to nearby connections. The world comes from `Tests/Shared/TickWorld.cs`, shared with the guard test. The server and the connections are hand-written fakes (`FakeServer`, `FakeConnection`) that do not allocate: the connection discards the packet, so there is no socket or serialization.
- `FarMonstersBenchmark.FarMonsters_Tick` (S2-02): one 10 ms tick (100 Hz) with 10 players together and the monsters spread over the map, almost all with nobody near. 4000 is the fullest real map; 70 000 is a process with all the maps; 0 is the cost of the players.
- `PlayerMoveBenchmark.Player_Move`: one player walking among 10 or 50 others. It measures the `CharacterMoveHandler` (validation and broadcast to all players in view) and the tick after it (`Map.Update` sees again who is in view of the player that moved).
- `EventSystemBenchmark.Events_Tick` (S1-148): one tick of the timed events (pings, affects, items on the ground, respawns) with 1000 or 20 000 pending, none or 1 % due per tick.
- `PacketSerializationBenchmark`: serialization of `CharacterMoveOut` (cost per packet of the broadcast) and of `ShopOpen` (the biggest packet: 40 items with 7 bonuses each), and deserialization of `CharacterMove` from a stream (the read path).

## Results

### PacketSerializationBenchmark

| Method                                   | Mean         | Error         | StdDev     | Gen0   | Allocated |
|----------------------------------------- |-------------:|--------------:|-----------:|-------:|----------:|
| Serialize_CharacterMoveOut               |     7.344 ns |     18.260 ns |   1.001 ns |      - |         - |
| Serialize_ShopOpen                       | 9,958.465 ns | 17,582.143 ns | 963.737 ns |      - |         - |
| Deserialize_CharacterMoveFromStreamAsync |   335.807 ns |    311.050 ns |  17.050 ns | 0.0038 |      32 B |

### WorldUpdateBenchmark

| Method     | _mobAmount | _playerAmount | Mean         | Error        | StdDev       | Allocated |
|----------- |----------- |-------------- |-------------:|-------------:|-------------:|----------:|
| World_Tick | 0          | 0             |     73.56 ns |     78.52 ns |     4.304 ns |         - |
| World_Tick | 0          | 1             |     81.59 ns |     59.85 ns |     3.280 ns |       1 B |
| World_Tick | 0          | 10            |    230.83 ns |    539.31 ns |    29.561 ns |       1 B |
| World_Tick | 100        | 0             |  2,074.37 ns |  6,159.44 ns |   337.620 ns |         - |
| World_Tick | 100        | 1             |  1,258.46 ns |  1,231.75 ns |    67.517 ns |       1 B |
| World_Tick | 100        | 10            |  1,525.83 ns |  1,900.82 ns |   104.190 ns |       1 B |
| World_Tick | 1000       | 0             | 11,208.39 ns | 10,008.59 ns |   548.605 ns |       1 B |
| World_Tick | 1000       | 1             | 18,221.52 ns | 61,729.79 ns | 3,383.618 ns |       1 B |
| World_Tick | 1000       | 10            | 13,567.67 ns | 38,283.59 ns | 2,098.453 ns |       1 B |

### PlayerMoveBenchmark

Separate run, on branch `perf/nearby-sem-boxing` (2026-12-20, same machine, `--job short`). The times have the wide `Error` of `ShortRun`.

| Method      | _playerAmount | Mean     | Error    | StdDev   | Gen0   | Allocated |
|------------ |-------------- |---------:|---------:|---------:|-------:|----------:|
| Player_Move | 10            | 516.6 ns | 821.6 ns | 45.03 ns | 0.0048 |      40 B |
| Player_Move | 50            | 4,238 ns | 2,562 ns | 140.4 ns |      - |      40 B |

### FarMonstersBenchmark

Before and after idle monsters sleep between steps (branch `perf/monstros-perto`, 2026-12-21, same machine, `--job medium --iterationTime 250`, two runs of each, interleaved).

| _mobAmount | Before | After | Allocated before | Allocated after |
|----------- |------:|-------:|--------------:|---------------:|
| 0          | 180 / 183 ns | 184 / 182 ns | - | - |
| 4000       | 53,4 / 42,9 µs | 24,4 / 25,5 µs | 102 B | 2 B |
| 70000      | 2,45 / 2,67 ms | 1,26 / 1,16 ms | 1839 B | 66 B |

### EventSystemBenchmark

S1-148 (branch `perf/regen-e-ritmo`, 2026-12-21, same machine, `--job short`, one run with the machine loaded at ~55 % CPU: indicative). One tick of `EventSystem.Update` with N pending events; `_duePercent` 1: one in every hundred runs on each tick (each one every second at 100 Hz).

| _events | _duePercent | Mean | Allocated |
|-------- |------------ |-----:|----------:|
| 1000 | 0 | 1,42 µs | - |
| 1000 | 1 | 1,95 µs | - |
| 20000 | 0 | 33,8 µs | - |
| 20000 | 1 | 39,9 µs | - |

The cost is that of visiting every event on each tick (~1,7 ns each); the ones that run add little. 20 000 is the worst case of every monster group on every map dead at the same time.

## Notes

- **`World_Tick` allocations (S1-82).** Before S1-82, the up to 87 B per tick came almost all from the NSubstitute substitutes, which record every call received. They were `IServerBase.Clock`, read on each mob move, and the `Send` of each connection. With 1000 mobs and 10 players, it was ~70 of ~71 B per tick.
- **What the server still allocates** is ~0,6 B per tick, all in mob moves:
  - one `CharacterMoveOut` (40 B) per move, shared by all players in view. The connection queues the object and serializes it later, so it cannot be reused without changing the network layer;
  - the quad tree subdividing where the mobs walk. It never merges nodes, so it grows with the area visited.

  `BenchmarkDotNet` rounds this to 1 B. `Game.Tests/TickAllocationTests` guards this value in CI, with a ceiling of 0,8 B per tick.
- **Fix in S1-82:** the broadcast of mob movement (`MonsterEntity.Goto`) walked `NearbyEntities` through the interface and allocated an enumerator (~40 B) per move. It now walks the list directly.
- `Player_Move` (one player walking among others, with the move packet and the tick after it) only allocates its own `CharacterMoveOut` (40 B, shared by all players in view).
- `Deserialize_CharacterMoveFromStreamAsync` allocates 32 B per call: the `async` state machine.
