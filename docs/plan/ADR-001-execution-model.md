# ADR-001 — Execution model: one simulation thread

Status: **accepted** (December 2026)
Persistence is in [ADR-003](ADR-003-write-behind.md) and the session and the player's exit are in [ADR-004](ADR-004-session-and-saving.md).

## Context

Code analysis in December 2026 (after the upstream merge):

- Each received packet is handled immediately in the read task of its own connection
  (`Connection.ExecuteAsync` → `GameConnection.OnReceiveAsync` → `ServerBase.CallListenerAsync`).
  At the same time, the `GameServer` runs the tick that updates maps and entities.
- Handlers such as `CharacterMoveHandler` and `AttackHandler` walk `Entity.NearbyEntities`
  and `Map._entities` (plain `List<T>`) while the tick changes them. Result: `Collection was modified`
  exceptions, which `ServerBase` turns into `connection.Close()` →
  **players disconnected at random**. HP, affects and inventories also suffer races.
- There is blocking I/O inside the tick (`.Wait()`, `.Result`, `GetAwaiter().GetResult()`
  in `PlayerEntity`, `World`), which freezes the whole world while the DB responds.
- The tick runs at 100 Hz and updates all monsters on all maps, with or without players.
- `Map.GetEntity(vid)` is a linear search; each packet uses reflection and creates a DI scope;
  each connection has a send thread that wakes up every 1 ms and does one flush per packet.

## Decision

1. **One simulation thread per game process** (later, optionally, one per map,
   with no state shared between them).
2. **The network only reads and writes bytes.** Reading deserializes, validates limits and puts
   `(connection, packet)` in a bounded `Channel<T>` per connection (flood protection).
3. **Start of each tick:** drain the input queue (with a maximum budget per connection per
   tick) and run the handlers. Then: timers/events, AI, movement, combat, neighborhood.
4. **End of each tick:** what the tick sent to each connection goes out in one write. `Send` only puts the
   packet in the queue; at the end of the tick, each connection with packets requests its writer, which runs on the
   thread pool, serializes the queue into a buffer (`ArrayPool`) and does one `WriteAsync`. There is only one
   writer at a time per connection, so the order is that of the `Send` calls. Outside the tick (login,
   handshake, auth) sending is immediate, and may carry what the tick already put in the queue.
   Serialization stays outside the tick. Therefore, a packet does not change after `Send`: the arrays
   and lists it carries are copies or no longer change. A connection with more than
   `Hosting:MaxQueuedSendBytes` waiting is closed.
5. **Write-behind persistence:** the tick publishes immutable snapshots to a queue; a background
   service writes in batches. Asynchronous reads (e.g. loading a player) come back
   to the tick as messages.
6. **Frequency:** 25 Hz by default (configurable). Movement is interpolated by the client.
7. **Space:** sectree (a grid of cells) per map; neighborhood and broadcast by cells;
   AI and regeneration only in cells with players within a configurable radius.
8. **Packet dispatch generated at compile time** (the serializer generator already exists):
   no reflection or `Activator` per packet; stateless singleton handlers.
9. **Async forbidden in the tick:** a (Roslyn) analyzer flags `await`, `.Wait()`, `.Result`
   in types marked `[SimulationThread]`.

## Consequences

- No more races and random disconnections; the gameplay code becomes simple (no locks).
- Handlers can no longer `await` the DB directly: they need the request → response pattern.
  It is the biggest change for whoever writes gameplay, and so it is documented with examples.
- Performance comes to depend on one core per game process; we scale with channels and
  maps in separate processes, like the original Metin2.
- We need load tests to validate it (see `HEADLESS-TESTS.md`).

## Migration plan (incremental, no big bang)

1. Input queue + running the handlers inside the tick (fixes the races right away).
2. Remove blocking I/O from the tick; write-behind persistence.
3. Batched sending per tick; remove the per-connection send thread.
4. Dictionary by VID and sectree; AI only near players; 25 Hz.
5. Dispatch generated at compile time; anti-async analyzer in the tick.

Each step goes in with a before/after load test.

## Discussion upstream

- **19 Dec 2026:** proposal posted in upstream issue #385
  ([comment](https://github.com/MeikelLP/quantum-core-x/issues/385#issuecomment-7874861419)),
  with reference to #399, #29 and #363. We asked the maintainer whether the direction suits him and whether he prefers
  small PRs upstream (steps 1 to 3 of the migration plan) or for it to stay in the fork.
  Status: **waiting for a reply**. Note: in #401 the maintainer said he prefers features
  before performance; for that reason the comment presents step 1 as a fix for the disconnections.
