# Security E2E scenario matrix (S0-08)

Owner: `qa-automation`. Code state checked on 19 Dec 2026 (`main` at `2a8f4040`), with the
fixes from the review of PR #6 (`code-reviewer` and `security-engineer`). Updated with S1-28 (PR of
S1-04): note 1, SEC-23, SEC-39, SEC-46, SEC-48 and SEC-52.

Each scenario describes a cheating bot (what it sends and the expected result on the server) and the
control with a normal bot, so there are no false positives. The scenarios go into `Tests/E2E`
(S0-05) as the headless client (S0-04) supports them. This document is only the specification:
there is no code or tests.

Inspiration: the `*Security` integration tests of open-mt2 (`test/integration/game`, GPL-3.0).
Only the ideas for the scenarios come from there; no code was copied. The open-mt2 file name is
given in each scenario that came from it.

## How to read

- **Today: should pass already.** Our code already has the defense; the scenario goes in as a regression test.
- **Today: fails until X.** The defense does not exist yet. The scenario goes in as a known failure, marked
  with the item ID, and the owner of that item removes the mark in the fix PR (rule "a bug first becomes
  a failing scenario"). When the item is not yet in the BACKLOG, it appears as `P-A` to `P-H`
  (proposals at the end of the document, for the `producer` to assign an ID).
- **Connection:** "kept" means the bot keeps playing and the following packets are
  processed; "closed" means the server closes the socket and saves the player once.
- **Log:** today there is no counter of invalid packets. Until there is a metric (proposed in S1-06), the
  scenario checks the log (`ILogger` captured by the test host), with no payload or token.
- **Evidence:** each scenario gives the file and method where the defense is (or is missing); no line
  numbers, which age. Paths are relative to the repo root.

Bot capabilities that each scenario asks for (for S0-04):

- **Normal:** the high-level API (`ConnectAsync`, `EnterGameAsync`, `MoveToAsync`, `AttackAsync`...).
- **Raw:** send arbitrary bytes, several packets in a single write, a packet split in two writes,
  close the socket midway.
- **Multi:** two connections of the same account or the same token.
- **State:** assertions on the server state through the host's `IServiceProvider` (`IWorld`, repositories,
  DB), and not only on the packets the bot receives.

## Notes for whoever implements the scenarios

1. **PID 1 is the control GM only in Development.** The migrations' seed creates the `admin` account (password
   `admin`) with the character `Admin`, `Id = 1` (`src/Data/Game.Persistence/Entities/Player.cs`), and the
   `PermUser` seed (`src/Data/Game.Persistence/Entities/PermUser.cs`) gives the `Operator` group to `PlayerId = 1`.
   Since S1-19 (PR #18), startup outside Development removes that group from it
   (`GameDbContext.RevokeSeedOperatorOutsideDevelopmentAsync`, also in `SingleHost.MigrateAsync`), and since
   S1-30 (PR #29) it also locks the `admin` account (`LockSeedAccountOutsideDevelopmentAsync`). The
   `TestServer` of `Tests/E2E` starts in Development, so there `Admin` is still a GM. On a new SQLite DB,
   the characters the bots create start at PID 2 and have no groups (checked in `Tests/E2E`, S0-05). To
   have a control GM (useful for giving items and gold), a bot logs in with the `admin` account and selects `Admin`; the
   other bots are normal players.
2. **In-memory cache.** In `Single`, `PersistAsync` in
   `src/Data/Core.Caching/InMemory/InMemoryRedisStore.cs` does nothing (the key's TTL stays) and
   pub/sub works inside the process. The token scenarios (SEC-12, SEC-13) have to respect these
   times; the case "token persisted without TTL" can only be reproduced against Valkey/Redis.
3. **Handlers run on the connection thread** until S1-01. Always wait for a condition or for a
   packet with a timeout; never `Thread.Sleep`.
4. **Damage:** today the server sends debug damage lines by chat to the attacker and the victim
   (`SendDebugDamage` in `src/Libraries/Game.Server/World/Entities/Entity.cs`). The combat scenarios
   check the `DamageInfo` and the HP on the server, not those lines, which may disappear in S2-04.
5. Coordinates, distances and concrete limits (range, cadence, chat window) are fixed by the
   owner of each item; the values below are those of the original behavior, for guidance.
6. **Item assertions** always check the three sources: memory (the entity's inventory), cache and DB
   (read directly through the repository), and preferably also after logging in again.

---

## Network and framing

### SEC-01 · Packets together and split
- **Cheating bot:** two valid packets (two `ItemMove`) in a single write; a `ChatIncoming` split
  in two writes 50 ms apart; the sequence byte at the end of each CG packet.
- **Expected:** the three packets processed in order; connection kept.
- **Normal bot:** the same flow through the normal API.
- **Defense:** S1-06 (do not regress). **Today: should pass already.** `src/Libraries/QuantumCore.Protocol/PacketReader.cs`,
  `EnumerateAsync`, reads field by field with `ReadExactlyAsync`, so it does not depend on TCP boundaries.
- **Bot:** raw. open-mt2: `packetFraming`.

### SEC-02 · Implemented packet with no effect in the middle of traffic
- **Cheating bot:** `SyncPosition` (which the real client sends when clearing the victim list) followed by
  an `ItemMove` in the same write; then the same `SyncPosition` split in two writes.
- **Expected:** the `SyncPosition` is read (since S2-08 it is checked and resent to those nearby; a VID that does not exist is
  ignored); the `ItemMove` behind it is executed; connection kept.
- **Normal bot:** normal combat with periodic `SyncPosition` loses no movements or attacks.
- **Defense:** S1-06. **Today: should pass already.** In `src/Libraries/Game.Server/PacketHandlers/Game/`,
  `ShootHandler`, `FlyTargetingHandler` and `CharacterPositionHandler` exist and do nothing (the
  `SyncPositionHandler` does since S2-08); a packet defined without a handler only gives a warning in
  `src/Core/Core/Networking/ServerBase.cs`, `CallListenerAsync`, and reading continues.
- **Bot:** raw. open-mt2: `unimplementedHeaderResyncSecurity`.

### SEC-03 · Unknown header
- **Cheating bot:** after entering the game, a header byte that exists in no protocol
  (e.g. `0xEE`) followed by an `ItemMove`, in the same write; 1 s later, another `ItemMove`.
- **Expected:** the connection closes, as in the original (`input.cpp`: `UNKNOWN HEADER` and `PHASE_CLOSE`): without a
  size there is no way to find the next header, so the `ItemMove` of the same write is not executed.
  The header is logged as a warning (at most one per second, with the count), without payload.
- **Normal bot:** never sends unknown headers; zero log entries.
- **Defense:** S1-06 (PR #49) and S1-51. **Today: should pass already.**
  `src/Libraries/QuantumCore.Protocol/PacketReader.cs`, `EnumerateAsync`, logs the header and ends the
  read, and the connection closes. Tests: `UnknownHeader_EndsTheReadAsync` (`Core.Tests`) and
  `Sec03_UnknownHeader_ClosesTheConnectionAsync` (`E2E`).
- **Bot:** raw. open-mt2: `packetFraming` (unknown header case).

### SEC-04 · Original protocol packet that we do not implement yet
- **Cheating bot:** a CG packet that the original client sends, with the original's size, but that is not
  defined in `src/Libraries/QuantumCore.Protocol/Packets/Game` (the list comes from the S0-02 capture), followed by an `ItemMove`.
- **Expected:** the server skips exactly the known size, logs at debug level (it is legitimate traffic,
  not a warning) and executes the `ItemMove`; connection kept.
- **Normal bot:** uses the UI of features we do not have yet (e.g. trade) and is not disconnected.
- **Defense:** S1-49. **Today: should pass already.** `src/Libraries/QuantumCore.Protocol/OriginalClientPackets.cs`
  has the original's fixed sizes for the CG packets we do not define yet, and the `PacketReader` skips them
  (on the server only). The variable-size ones (text 0x40, messenger 0x43, own shop 0x37, guild
  symbol upload 0x70) and an unknown subheader of a defined header still close the connection.
  Tests: `OriginalPacketWeDoNotDefine_IsSkippedBySizeAsync` (one per packet in the table, `Core.Tests`) and
  `Sec04_OriginalPacketWeDoNotDefine_IsSkippedAndTheNextOneRunsAsync` (`E2E`).
- **Bot:** raw. open-mt2: `unimplementedHeaderResyncSecurity`.

### SEC-05 · Dynamic size above the buffer or below the minimum
- **Cheating bot:** `ChatIncoming` with the `Size` field at 60,000 (above the `BufferSize` of 4096); on another
  connection, `Size` at 0 (smaller than the fixed part of the packet).
- **Expected:** connection closed and logged; the server keeps accepting connections and the other bots
  notice nothing.
- **Normal bot:** chat messages of 1 to 512 characters pass.
- **Defense:** S1-06. **Today: should pass already.** The code generated by
  `src/Libraries/QuantumCore.Protocol.Generators/DeserializeGenerator.cs` reads into a buffer of
  `NetworkingConstants.BufferSize`; in `src/Libraries/QuantumCore.Protocol/SerializerExtensions.cs`
  (`ReadStringFromStreamAsync`) the `AsMemory(0, size)` gives `ArgumentOutOfRangeException`, the `PacketReader`
  rethrows it as `InvalidOperationException` and the connection closes. S1-06 should replace this with an
  explicit check, without changing the result.
- **Bot:** raw. open-mt2: `packetFraming` (absurd size).

### SEC-06 · Hanging incomplete packet and silent connection
- **Cheating bot:** `ChatIncoming` announcing 4000 bytes and sending only 10; then sends nothing more
  and does not answer the `Ping`. Variant: 200 open connections that stay idle at the handshake.
- **Expected:** connection closed after a read timeout (e.g. 30 s) or after failing the `Pong`s;
  idle connections do not hold resources forever.
- **Normal bot:** idle in town for 10 min, answering the `Ping`, stays connected.
- **Defense:** S1-50 (PR #91). **Today: should pass already** (`ReadTimeoutTests`, `ConnectionTimeoutTests`). What
  there was before S1-50:
  `ReadExactlyAsync` in `src/Libraries/QuantumCore.Protocol/PacketReader.cs` waits with no deadline;
  `src/Libraries/Game.Server/PacketHandlers/PongHandler.cs` only renews TTLs in the cache and nothing closes
  a connection that stopped answering.
- **Bot:** raw.

### SEC-07 · Exception inside a handler
- **Cheating bot:** `SelectCharacter` of an empty slot (the handler throws `InvalidOperationException`);
  in game, `Attack` with the VID of an item on the ground (`GroundItem.GetPoint` throws `NotImplementedException`).
- **Expected:** exception logged; the request is ignored; connection kept and state unchanged.
- **Normal bot:** selects a slot with a character and enters.
- **Defense:** S1-06 (PR #49). **Today: should pass already** (`HandlerException_IsLoggedOnceASecondAndKeepsTheConnectionAsync`,
  `Core.Tests`). Before S1-06, `src/Core/Core/Networking/ServerBase.cs`, `CallListenerAsync`, caught the
  exception and called `connection.Close()`. Origin of the exceptions:
  `src/Libraries/Game.Server/PacketHandlers/Select/SelectGameCharacterHandler.cs` and
  `src/Libraries/Game.Server/World/Entities/GroundItem.cs`.
- **Depends on P-C:** the `SelectCharacter` of an empty slot has to be sent in the `SELECT` phase, which is the
  right one, so the phase filter does not discard it before it reaches the handler. The owner of P-C must keep
  this scenario green (or change the example).
- **Bot:** normal (with packets by hand). open-mt2: `itemPickupEntityTypeSecurity` (the inverse idea).

### SEC-08 · Packets that come after one that closes the connection
- **Cheating bot:** in a single write, a `CharacterMove` with an invalid movement type (the handler closes the
  connection) followed by an `ItemMove` from slot 0 to 5.
- **Expected:** the `ItemMove` is not executed (the item stays in slot 0, in memory and in the DB); connection
  closed; player saved once.
- **Normal bot:** does not apply (never sends the invalid packet).
- **Defense:** S1-06 / S1-01. **Today: should pass already.** `src/Core/Core/Networking/Connection.cs`,
  `Close`, closes the `TcpClient` and the next read fails. Note: `OnCloseAsync` in
  `src/Libraries/Game.Server/GameConnection.cs` runs twice (with `expected = true` from the handler and
  with `false` when the read loop ends); the scenario must also check that the player is only
  saved once and that nothing is saved after leaving the world.
- **Bot:** raw, state. open-mt2: `drainLoopLifecycleSecurity`, `logoutSaveOnLeave`.

### SEC-09 · Game packet flood
- **Cheating bot:** 5000 `TargetChange` (or back-and-forth `ItemMove`) in one second.
- **Expected:** the connection's input queue is bounded; above the limit the packets are discarded
  or the connection closes, with a log; the tick p99 of the other bots does not rise.
- **Normal bot:** 10 bots playing alongside notice no delay.
- **Defense:** S1-01 (bounded `Channel<T>`). **Today: fails until S1-01.** There is no limit:
  `src/Core/Core/Networking/ServerBase.cs`, `CallListenerAsync`, creates a DI scope and invokes the handler
  by reflection, on the connection thread, for each packet.
- **Bot:** raw, state.

## Authentication and session

### SEC-10 · Brute force on auth
- **Cheating bot:** 20 consecutive `LoginRequest` with wrong passwords, on the same connection and then on
  new connections.
- **Expected:** `WRONGPWD` on the first attempts; from N on (e.g. 3 per connection, 10 per account and 10 per IP in 5 min) the connection closes and the account/IP is blocked for a few minutes; the password never appears
  in the log.
- **Normal bot:** right password on the first try; or wrong once and right afterwards.
- **Defense:** P-A. **Today: fails until P-A.** `src/Libraries/Auth.Server/PacketHandlers/LoginRequestHandler.cs`,
  `ExecuteAsync`, answers `WRONGPWD` to all of them and the connection stays open; the counter
  `DROP_CONNECTION_AFTER_ATTEMPTS` only exists for accounts that are already connected.
- **Bot:** raw (auth only).

### SEC-11 · Invalid token or token of another account
- **Cheating bot:** `TokenLogin` with a random key; with the valid key of account A and username B.
- **Expected:** connection closed, no character list, with a log (without the key value in production).
- **Normal bot:** the right key and username receive the list.
- **Defense:** already exists. **Today: should pass already.**
  `src/Libraries/Game.Server/PacketHandlers/TokenLoginHandler.cs`, `ExecuteAsync`, checks the
  existence of the key and the username.
- **Bot:** raw.

### SEC-12 · Token replay after leaving
- **Cheating bot:** (a) account A does a full login, enters the game and leaves (closes the socket); right
  afterwards, a new connection sends the same `TokenLogin` (same key and username). (b) Account A does
  `TokenLogin`, receives the character list and closes the socket in the `SELECT` phase, without choosing a
  character; hours later, a new connection sends the same `TokenLogin`.
- **Expected:** refused and connection closed in both cases. The key is only valid for the session that received it
  and for the transition between cores, never after the session ends.
- **Normal bot:** login, leave and enter again with a new key from auth works.
- **Defense:** P-B. **Today: fails until P-B.**
  - (a) `src/Libraries/Game.Server/GameConnection.cs`, `OnCloseAsync`, deletes `account:token:{account}`
    but not `token:{key}` (it has the "todo enable expiry on auth token"); without the first, the "cross client"
    check of `src/Libraries/Game.Server/PacketHandlers/TokenLoginHandler.cs` passes
    (`validSession == 0`). The key lives until ~6 s after the last `Pong`
    (`src/Libraries/Game.Server/PacketHandlers/PongHandler.cs` renews the TTL) and, if the session ended before
    the first `Pong`, it stays without a TTL in Redis (the `TokenLoginHandler` does `PersistAsync`).
  - (b) With a null `Player`, `OnCloseAsync` deletes nothing: `account:token:{account}` stays with the one-day
    TTL that the `TokenLoginHandler` gave it and with the same value as the key, so the replay passes
    for a day (against Redis; with the in-memory cache, until `token:{key}` expires).
  - In the E2E with the in-memory cache, case (a) has to repeat within the ~6 s after the last `Pong` (or within the
    30 s of the initial TTL).
- **Bot:** multi, raw. open-mt2: `duplicateSessionSecurity`, `twoConnectionLogin` (the original
  client reuses the same key on a second connection: the defense has to let that through
  when the first one has already closed inside the transition, and only that).

### SEC-13 · The same token on two connections at the same time
- **Cheating bot:** account A is in game; a second connection sends the same `TokenLogin` and selects
  the same character. Dupe variant: drop gold in one session and pick it up in the other.
- **Expected:** the second connection is refused (or the first is closed and saved before the second
  loads); there are never two live `PlayerEntity` of the same account.
- **Normal bot:** a single session per account.
- **Defense:** P-B. **Today: fails until P-B.** With the session alive, `account:token:{account}` equals the key,
  so the second connection passes all the checks of
  `src/Libraries/Game.Server/PacketHandlers/TokenLoginHandler.cs` and can create another entity for the
  same DB row.
- **Bot:** multi, state. open-mt2: `duplicateSessionSecurity`.

### SEC-14a · Second login through auth with the account in game: exclusivity
- **Cheating bot:** account A is in game; another bot does `LoginRequest` with the right password of the same
  account, twice in the same minute.
- **Expected:** the first attempt receives `ALREADY`; the second drops session A and receives a key;
  at no moment are both in game.
- **Normal bot:** a single login.
- **Defense:** already exists. **Today: should pass already.**
  `src/Libraries/Auth.Server/PacketHandlers/LoginRequestHandler.cs`, `DecideAlreadyLoggedInStatusAsync`,
  publishes `account:drop-connection` and `src/Libraries/Game.Server/SessionManager.cs`, `OnAuthDrop`, closes
  A's connection.
- **Bot:** multi, state.

### SEC-14b · Second login through auth with the account in game: save before loading
- **Cheating bot:** the same flow as SEC-14a, but A gains gold (or moves an item to another slot) just before
  the second `LoginRequest`.
- **Expected:** the new session loads the state with A's change: A is saved before the new
  session reads the character.
- **Normal bot:** leaving and entering again keeps the state.
- **Defense:** S1-03. **Today: fails until S1-03** (known failure from the start). The close is asynchronous
  (pub/sub) and `OnAuthDrop` uses `Close()` with `expected = true`, which in
  `src/Libraries/Game.Server/GameConnection.cs`, `OnCloseAsync`, despawns without saving; the save only
  comes in the second `OnCloseAsync`, with no guaranteed order relative to the new session's `TokenLogin`.
- **Bot:** multi, state.

### SEC-15 · Repeated login packets inside the game
- **Cheating bot:** already in game and wounded, resends `EnterGame`; in another case resends `SelectCharacter`;
  in another resends `TokenLogin`.
- **Expected:** ignored (or connection closed): in the original each phase has its own set of handlers and
  a packet from another phase is not accepted. There is still a single live entity, the HP does not change and the phase
  stays `GAME`.
- **Normal bot:** the normal flow goes through each phase once.
- **Defense:** P-C. **Today: fails until P-C.** `src/Core/Core/Networking/ServerBase.cs`,
  `CallListenerAsync`, does not look at the phase.
  `src/Libraries/Game.Server/PacketHandlers/Loading/EnterGameHandler.cs` puts the same entity back in the
  spawn queue and resends the inventory;
  `src/Libraries/Game.Server/PacketHandlers/Select/SelectGameCharacterHandler.cs` creates a second
  `PlayerEntity` and the old one stays on the map with no connection (confirmed in the review);
  `src/Libraries/Game.Server/PacketHandlers/TokenLoginHandler.cs` goes back to `SELECT` with the player on the map.
- **Bot:** raw, state. open-mt2: `loginPacketReplaySecurity`.

### SEC-16 · Game packets before login
- **Cheating bot:** right after the handshake, without `TokenLogin`, sends `ItemMove`, `Attack`, `ChatIncoming`
  and `GuildInviteIncoming`.
- **Expected:** connection closed; nothing executed; server with no unhandled exceptions.
- **Normal bot:** does not apply.
- **Defense:** already exists (and P-C makes it explicit). **Today: should pass already.** The handlers in
  `src/Libraries/Game.Server/PacketHandlers/Game/` close when `Player` is null; the guild ones
  (`Guild/GuildInviteHandler.cs` and the others) give `NullReferenceException` (`Player!`) and
  `CallListenerAsync` closes. With S1-06 the exception no longer closes the connection for the latter, so P-C
  has to come in before or at the same time.
- **Bot:** raw.

## Items

### SEC-17 · Repeated pickup of the same item
- **Cheating bot:** drops 1000 gold and, in another case, a stack of 200 potions; in a single write sends 5×
  `ItemPickup` with the same VID. Variant: two bots pick up the same VID at the same time.
- **Expected:** credited once; after logging in again, a single row of the item in the DB **and** a single one in the
  inventory (not two references to the same `Id` in different slots); the other requests ignored without
  an error.
- **Normal bot:** one pickup credits once.
- **Defense:** P-D (S1-01 alone is not enough: the 5 requests fall in the same tick). **Today: fails until P-D.**
  `src/Libraries/Game.Server/World/Map.cs`, `DespawnEntity`, only puts the item in the removal queue of the
  next tick and `GetEntity` still finds it;
  `src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`, `PickupAsync`, does not mark the item as
  picked up: the gold is credited 5 times and the same instance is placed in several slots.
- **Bot:** raw, state. open-mt2: `itemPickupIdempotencySecurity`.

### SEC-18 · Pickup from a distance and of someone else's item
- **Cheating bot:** bot B, 2000 units away on the same map, sends `ItemPickup` with the VID of a monster drop that
  belongs to A, and with the VID of gold dropped by a monster for A.
- **Expected:** ignored: out of pickup range (~300 units in the original) and, during the ownership
  time, only the owner (or the party, depending on the distribution) picks it up; gold follows the same rules.
- **Normal bot:** the owner, next to the item, picks it up.
- **Defense:** P-D. **Today: fails until P-D.** Neither `src/Libraries/Game.Server/PacketHandlers/Game/ItemPickup.cs`
  nor `PlayerEntity.PickupAsync` (`src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`) check
  distance; the owner is only checked for items, not for gold (`ItemId == 1` exits first).
- **Bot:** normal, state. open-mt2: `itemPickupSecurity`.

### SEC-19 · Pickup of something that is not an item
- **Cheating bot:** `ItemPickup` with its own VID, with the VID of another player and of a monster.
- **Expected:** ignored, no exception, connection kept.
- **Normal bot:** picks up a real item afterwards.
- **Defense:** already exists. **Today: should pass already.**
  `src/Libraries/Game.Server/PacketHandlers/Game/ItemPickup.cs`, `ExecuteAsync`, exits if the entity is not a
  `GroundItem`.
- **Bot:** normal. open-mt2: `itemPickupEntityTypeSecurity`.

### SEC-20 · Dropping more than the stack
- **Cheating bot:** stack of 5 potions; `ItemDrop` with `Count` 200.
- **Expected:** refused; stack intact (5, same slot, DB equal); nothing on the ground; server alive.
- **Normal bot:** drops 2 of 5 and keeps 3.
- **Defense:** already exists. **Today: should pass already.**
  `src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`, `DropItemAsync`, exits if `count > item.Count`.
- **Bot:** normal, state. open-mt2: `itemDropSecurity`.

### SEC-21 · Drop with count 0
- **Cheating bot:** stack of 5 potions; `ItemDrop` with `Count` 0.
- **Expected:** treated as the whole stack (like the original) or refused; an item with count 0 never appears on the
  ground.
- **Normal bot:** drops the whole stack with the value the client sends.
- **Defense:** P-D. **Today: fails until P-D.**
  `src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`, `DropItemAsync`: with 0 it takes the partial
  branch, `item.Count -= 0`, and `CreateItem(proto, 0)` (`src/Libraries/Game.Server/ItemManager.cs`) puts
  an item with count 0 on the ground.
- **Bot:** normal, state.

### SEC-22 · Partial drop and disconnecting right after
- **Cheating bot:** stack of 10; drops 3 and closes the socket in the same write; enters again; picks up the 3.
- **Expected:** after coming back, 7 in the inventory (memory and DB) and 3 on the ground; after the pickup, 10;
  nothing created or lost.
- **Normal bot:** the same without disconnecting.
- **Defense:** already exists (review with S1-03). **Today: should pass already.**
  `src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`, `DropItemAsync`: the partial branch saves
  `item.Count` and puts a new instance on the ground (with no `Id`, which the pickup inserts into the DB).
- **Bot:** raw, state. open-mt2: `partialDropPersistenceSecurity`.

### SEC-23 · Dropping the whole stack with another stack of the same item
- **Cheating bot (and also a normal player, unintentionally):** two stacks of the same proto (potion 27001,
  5 in slot 0 and 5 in slot 1); drops the whole stack of slot 0.
- **Expected:** the stack in slot 1 is still in the DB and in the cache, intact.
- **Normal bot:** it is the same case: this is data loss in normal play, not only cheating.
- **Defense:** S1-12 (PR #10). **Today: should pass already.** What there was before S1-12:
  `src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`, `DropItemAsync`, calls
  `DeletePlayerItemAsync(PlayerId, ItemId)` (`src/CorePluginAPI/Extensions/ItemExtensions.cs`) and
  `src/Data/Game.Persistence/ItemRepository.cs`, `DeletePlayerItemAsync`, deletes by `PlayerId` and
  `ItemId`, which is the proto's vnum and not the instance's `Guid Id`: it deletes from the DB all the stacks of that proto
  of the player. The extension deletes the cache key `item:{vnum}`, but the repository saves in `item:{Guid}`,
  so the real cache entry stays. The loss shows when the inventory is read again from the DB
  (restart or expired cache); the scenario checks the DB directly.
- **Bot:** normal, state.

### SEC-52 · Dropping the whole stack and picking it up again
- **Cheating bot (and also a normal player, unintentionally):** a single item of that proto (e.g. a sword,
  or the only stack of potions); drops it whole and picks it back up. Variant: another player picks it up.
- **Expected:** after the pickup, the item exists in the DB (one row, with the new owner and slot), in the cache
  and in the inventory; after logging in again (or restarting the server) it is still there.
- **Normal bot:** it is the same case: dropping and picking up is normal play.
- **Defense:** S1-12 (deleting by `Id` is not enough: the pickup has to insert when the row does not exist, or
  the drop does not delete and only changes owner/window). **Today: should pass already** (S1-12, PR #10; covered by
  `Tests/E2E/ItemTests.cs`, S1-04). What there was before S1-12:
  `src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`, `DropItemAsync`, deletes the row but puts the
  same `ItemInstance`, with the same `Id`, on the ground. On pickup, `Inventory.PlaceItemAsync`
  (`src/Libraries/Game.Server/PlayerUtils/Inventory.cs`) calls `SetAsync`/`PersistAsync`, which ends in
  `src/Data/Game.Persistence/ItemRepository.cs`, `SaveItemAsync`: with `Id != Guid.Empty` it only does
  `ExecuteUpdateAsync` by `Id`, which affects 0 rows. The item then only exists in the cache and disappears on the
  next DB read. Found by the `security-engineer` in the review of PR #6.
- **Bot:** normal, state.

### SEC-24 · Disconnecting midway through moving an item
- **Cheating bot:** `ItemMove` from slot 0 to 10 and closing the socket in the same write; enters again.
- **Expected:** the item is in a single slot (0 or 10), never in two or in none.
- **Normal bot:** moves and sees the item in the new slot after coming back.
- **Defense:** already exists (review with S1-03, which changes the moment of saving). **Today: should pass already.**
  `src/Libraries/Game.Server/PacketHandlers/Game/ItemMoveHandler.cs` finishes (and saves, through
  `PlayerEntity.SetItemAsync`) before the read notices the close.
- **Bot:** raw, state.

### SEC-25 · Slot or window out of range
- **Cheating bot:** `ItemUse`, `ItemMove`, `ItemDrop`, `ItemDestroy` and `ItemGive` with position 65535,
  with window `0xFF`; `ItemMove` of a potion to the weapon slot; `QuickBarAdd` at position 200.
- **Expected:** ignored, no exception, connection kept, inventory equal.
- **Normal bot:** uses and moves items in the 4 inventories and in the equipment.
- **Defense:** already exists. **Today: should pass already.** `GetItem`/`IsSpaceAvailable` in
  `src/Libraries/Game.Server/PlayerUtils/Inventory.cs` and `GetItem` in
  `src/Libraries/Game.Server/PlayerUtils/Equipment.cs` check bounds and return null/false;
  `src/Libraries/Game.Server/PlayerUtils/QuickSlotBar.cs` limits to 8 positions.
- **Bot:** normal (with values by hand).

### SEC-26 · NPC and shop from a distance
- **Cheating bot:** `ClickNpc` with the VID of a seller 5000 units away (same map) and then
  `ShopBuy`; `ClickNpc` with a nonexistent VID.
- **Expected:** outside the field of view the shop does not open and the purchase does not happen; the nonexistent VID is
  ignored (it is not a reason to close the connection).
- **Normal bot:** clicks the seller next to them and buys.
- **Defense:** P-D. **Today: fails until P-D.**
  `src/Libraries/Game.Server/PacketHandlers/Game/ClickNpcHandler.cs` does not check distance (opens the
  shop from anywhere on the map) and closes the connection when the VID does not exist.
- **Bot:** normal.

## Movement

### SEC-27 · Speed hack with short jumps
- **Cheating bot:** 30 jumps of 180 units every ~35 ms, alternating `WAIT` and `MOVE` (the shape of
  public multihacks).
- **Expected:** the position on the server does not go beyond what `MovementSpeed` allows in the elapsed time,
  with a latency margin; the excess is corrected (goes back to the last valid position) and logged; after
  N violations, connection closed.
- **Normal bot:** walks at its speed, reporting the position every ~300 ms, with no corrections for 1 h
  (criterion of S1-05).
- **Defense:** S1-05. **Today: should pass (S1-05 done in PR #40, `MovementValidator`).** Before S1-05,
  `src/Libraries/Game.Server/World/Entities/Entity.cs`: `Wait` wrote the position directly ("todo: Verify position possibility") and `Goto` accepted any
  destination; `src/Libraries/Game.Server/PacketHandlers/Game/CharacterMoveHandler.cs` calls them without validating.
- **Bot:** raw, state. open-mt2: `moveSpeedSecurity`.

### SEC-28 · Teleport out of the map or to a blocked cell
- **Cheating bot:** `CharacterMove` `WAIT` with coordinates of another map; another with a `BLOCK`
  or `OBJECT` cell; `MOVE` with a destination outside the map limits.
- **Expected:** refused; position unchanged; logged.
- **Normal bot:** walks next to walls and objects without being corrected.
- **Defense:** S1-05. **Today: should pass (S1-05 done in PR #40, `MovementValidator`).** Before S1-05, in
  `src/Libraries/Game.Server/World/Entities/Entity.cs`, `Wait` did not check limits or attributes and `Update` interpolated to the destination of `Goto` without checking
  the path; only `PlayerEntity.Move` (`src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`)
  checks attributes, and the client's movement does not go through it.
- **Bot:** normal (with coordinates by hand), state.

### SEC-29 · Unknown movement type
- **Cheating bot:** `CharacterMove` with type `0x7F` (not defined and without the skill flag).
- **Expected:** rejected and logged; the neighbors do not receive the movement.
- **Normal bot:** `MOVE`, `WAIT`, `ATTACK` and `COMBO` pass.
- **Defense:** already exists. **Today: should pass already.**
  `src/Libraries/Game.Server/PacketHandlers/Game/CharacterMoveHandler.cs` rejects and closes the connection.
- **Bot:** raw.

## Combat and skills

### SEC-30 · Attack out of range
- **Cheating bot:** 1500+ units from a monster (same map), sends `Attack` with its VID.
- **Expected:** no damage (no `DamageInfo`, monster HP equal), logged. Positive control: the same
  packet next to the monster does damage.
- **Normal bot:** melee next to the target and bow at the weapon's distance hit.
- **Defense:** S2-04. **Today: fails until S2-04.** `src/Libraries/Game.Server/World/Entities/Entity.cs`:
  `MeleeAttack` and `RangeAttack` have "todo verify victim is in range"; any VID on the map can be hit
  (`src/Libraries/Game.Server/PacketHandlers/Game/AttackHandler.cs`).
- **Bot:** normal, state. open-mt2: `attackRangeSecurity`.

### SEC-31 · Attack cadence
- **Cheating bot:** 50 `Attack` in 1 s on the same target, with a one-handed weapon.
- **Expected:** at most those that the weapon's and class's attack speed allows are accepted (with a
  margin); the rest is ignored and counted.
- **Normal bot:** continuous attack at the client's pace for 10 min with no rejected packets.
- **Defense:** S2-04. **Today: fails until S2-04.** There is no limit in
  `src/Libraries/Game.Server/PacketHandlers/Game/AttackHandler.cs` or in `Entity.Attack`
  (`src/Libraries/Game.Server/World/Entities/Entity.cs`).
- **Bot:** raw, state.

### SEC-32 · Invalid target on attack
- **Cheating bot:** `Attack` on its own VID; on the VID of an item on the ground; on a seller NPC outside a
  safe zone.
- **Expected:** ignored, no damage, connection kept.
- **Normal bot:** attacks monsters.
- **Defense:** S2-04 (target type) and S1-06 (the exception does not close the connection). **Today: fails until S2-04.**
  `Entity.Attack` (`src/Libraries/Game.Server/World/Entities/Entity.cs`) does not check the target: it
  damages itself; the item on the ground throws `NotImplementedException`
  (`src/Libraries/Game.Server/World/Entities/GroundItem.cs`) and closes the connection; the NPC takes damage
  (`Damage` in `src/Libraries/Game.Server/World/Entities/MonsterEntity.cs` does not distinguish NPCs).
- **Bot:** normal, state.

### SEC-33 · Restart while alive
- **Cheating bot:** wounded and alive, sends `/restart_here` and `/restart_town`.
- **Expected:** nothing happens: HP equal, position equal.
- **Normal bot:** dies and restarts; comes back with HP.
- **Defense:** already exists. **Today: should pass already.** `src/Libraries/Game.Server/Commands/RestartHereCommand.cs`
  and `RestartTownCommand.cs` call `PlayerEntity.Respawn`
  (`src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`), which exits if not dead.
- **Bot:** normal, state. open-mt2: `restartWhileAliveSecurity`.

### SEC-34 · Actions while dead
- **Cheating bot:** dead (without restarting), sends `Attack`, `PlayerUseSkill`, `CharacterMove` and `ItemUse`.
- **Expected:** everything ignored; stays dead; no damage dealt.
- **Normal bot:** restarts and only then attacks.
- **Defense:** S2-04 (the same validation point). **Today: fails until S2-04.** They do not check `Dead`:
  `Attack`, `Goto` and `Wait` in `src/Libraries/Game.Server/World/Entities/Entity.cs` and `UseActiveSkill` in
  `src/Libraries/Game.Server/Skills/PlayerSkills.cs`.
- **Bot:** normal, state. open-mt2: `deadStateLegalitySecurity`.

### SEC-35 · Skill not learned, of another class or on cooldown
- **Cheating bot:** `PlayerUseSkill` of a skill at level 0, of a skill of another class, and the same
  buff skill twice in a row.
- **Expected:** only the first valid use applies the affect; the rest is ignored.
- **Normal bot:** uses the skill when the cooldown ends.
- **Defense:** already exists (S2-04 adds cooldown by cast speed). **Today: should pass
  already.** `src/Libraries/Game.Server/Skills/PlayerSkills.cs`, `UseActiveSkill`, checks `CanUse`, level
  and `_cooldownExpiry`.
- **Bot:** normal, state.

### SEC-36 · Skill without SP
- **Cheating bot:** with SP 0, sends `PlayerUseSkill` of a learned buff skill.
- **Expected:** fails; no affect; SP stays 0. With enough SP, it spends the right cost.
- **Normal bot:** uses skills with SP and sees the bar go down.
- **Defense:** S1-09. **Today: fails until S1-09.** `src/Libraries/Game.Server/Skills/PlayerSkills.cs`,
  `UseActiveSkill`, neither checks nor spends SP.
- **Bot:** normal, state.

### SEC-37 · Derived speed above the maximum
- **Cheating bot:** (prepared by the host) equipment and affects that add movement and
  attack speed above the original's maximum.
- **Expected:** the value read stays at the original's maximum (in the manner of `GetLimitPoint`), the packet byte
  does not overflow and the movement validation (S1-05) uses the limited value.
- **Normal bot:** with normal equipment, the speed does not change.
- **Defense:** S2-05. **Today: fails until S2-05.** `src/Libraries/Game.Server/World/Entities/PlayerEntity.cs`,
  `CalculateMovement` and `CalculateAttackSpeed`, only limit to 255 (`byte.MaxValue`).
- **Bot:** state.

## Chat and commands

### SEC-38 · Flood of chat, shout and commands
- **Cheating bot:** 30 normal messages in under 1 s; 5 shouts in a row; 30 `/stat st` in under
  1 s (the effect is counted in the status points spent); a shout below level 15; 30 whispers in a row.
- **Expected, as in the original:**
  - on the 10th line within 5 s the connection closes (the original's CHAT_HACK), and only the first 9 pass;
  - the alternative mode `Game:Chat:FloodAction` = `Drop` only discards the excess, without closing, and a flood that continues
    closes the connection through the abuse counter;
  - commands do not count, as in the original: the 30 `/stat st` all spend a point (packet flooding is
    S2-35);
  - the shout has a 15 s cooldown and is only possible from level 15, with the original's message ("Precisas de
    ser nível 15 para poderes usar o Chamar.");
  - whispers have their own counter, the original's PMCounter, and do not count with the lines: in a burst (each one less than
    1 s after the previous) 4 pass and the 5th closes the connection right away; whispers to oneself do not count,
    whispers to a name that is not online do count. `Game:Chat:WhisperFloodAction` = `Drop` only discards them;
  - with a GM chat block (`AFFECT_BLOCK_CHAT`) no line, shout or whisper goes out, with the original's
    messages ("Faltam ... para o teu bloqueio de chat passar.", "O teu Chat está bloqueado."); blocked whispers
    do not count for the PMCounter.
- **Normal bot:** normal conversation (up to 9 lines in 5 s), a shout once in a while and whispers with more than 1 s
  between them all pass.
- **Defense:** P-F (S2-10). `PlayerEntity.AllowChat` and `CanShout`, called by
  `src/Libraries/Game.Server/PacketHandlers/Game/ChatIncomingHandler.cs`; `PlayerEntity.AllowWhisper` and
  `Whispered`, by the `WhisperHandler`.
- **Bot:** raw, state. open-mt2: `chatFloodSecurity`. Tests: `Game.Tests/ChatFloodTests`, E2E
  `FloodLimitTests`.

### SEC-39 · GM commands by a normal player
- **Cheating bot:** player without groups sends `/item 27001 200`, `/gold 1000000`, `/level 99`, `/goto`,
  `/kill <other>`, `/advance`, `/set`.
- **Expected:** "You don't have enough permission to use this command"; nothing changes.
- **Normal bot:** the control GM bot (`admin` account, `Admin` character, PID 1, in Development; see
  note 1) can use them.
- **Defense:** already exists. **Today: should pass already.** `src/Libraries/Game.Commands/CommandManager.cs`,
  `CanUseCommand`, requires the `Operator` group or the command's permission.
- **Bot:** normal, state.

### SEC-40 · Administration command open to everyone
- **Cheating bot:** normal player sends `/reload_perms` (and 50 times in a row).
- **Expected:** refused, like the other GM commands.
- **Normal bot:** the GM reloads the permissions.
- **Defense:** P-H. **Today: fails until P-H.** `src/Libraries/Game.Server/Commands/ReloadPermissionsCommand.cs`
  has `[CommandNoPermission]`: any player reloads the permissions of all players, with
  DB queries for each one. It is DB load abuse, not privilege escalation.
- **Bot:** normal.

### SEC-41 · `/stat` with points that are not base or values out of range
- **Cheating bot:** `/stat level`, `/stat gold`, `/stat_val hp 10`, `/stat st -5`, `/stat st 1000`;
  `/stat st` with no points available.
- **Expected:** only st/ht/dx/iq; the count stays in the range; never more is spent than the points
  available; the derived points do not change.
- **Normal bot:** `+` in the character window (1) and Ctrl+click (10).
- **Defense:** already exists (S0-07). **Today: should pass already.** `src/Libraries/Game.Server/Commands/StatValCommand.cs`
  uses the st/ht/dx/iq map, limits the count to 1..10 and to the available points.
- **Bot:** normal, state.

### SEC-42 · `/stat` above the original's maximum
- **Cheating bot:** with spare points, `/stat st` until it accepts no more.
- **Expected:** stops at 90 above the base value (original); no limit of 10 per command; blocked
  during polymorph.
- **Normal bot:** distributes points up to the maximum.
- **Defense:** S2-06. **Today: fails until S2-06.** `src/Libraries/Game.Server/Commands/StatValCommand.cs`:
  `StatMax = 99` and the limit of 10 per command.
- **Bot:** normal, state.

## PvP

### SEC-43 · `/pvp` without consent
- **Cheating bot:** A sends `/pvp B` once and attacks B; A sends `/pvp` with its own name.
- **Expected:** B receives a request; nobody enters a fight until B answers `/pvp A`; A's attack does no
  damage; `/pvp` on oneself is refused.
- **Normal bot:** A and B do `/pvp` to each other and fight.
- **Defense:** S1-11. **Today: fails until S1-11.** `src/Libraries/Game.Server/Commands/PvpCommand.cs`
  sends `Pvp` with fight mode to both right away and keeps no state.
- **Bot:** normal, state.

### SEC-44 · Attacking a player of the same empire without PvP
- **Cheating bot:** A sends `Attack` with B's VID (same empire, outside a safe zone, no `/pvp`,
  no guild war).
- **Expected:** no damage.
- **Normal bot:** after the mutual `/pvp`, the attack does damage.
- **Defense:** S1-11 (PvP state) and S2-04 (check on the attack). **Today: fails until S1-11.**
  `Entity.Attack` (`src/Libraries/Game.Server/World/Entities/Entity.cs`) only looks at the `NON_PVP` zone.
- **Bot:** normal, state.

## Party

### SEC-45 · Forged invite, answer and parameters
- **Cheating bot:** `PartyInviteRequest` with the VID of a monster or a nonexistent one; `PartyInviteAnswer`
  with the VID of a leader who did not invite it; a member who is not a leader invites another player;
  `PartyParameterIn` sent by someone who is not a leader.
- **Expected:** everything ignored or refused with a message; no party created or changed.
- **Normal bot:** the leader invites, the target accepts, the leader changes the distribution.
- **Defense:** already exists (S0-07). **Today: should pass already.** In
  `src/Libraries/Game.Server/PacketHandlers/Game/Party/`: `PartyInviteHandler.cs` stores the pending
  invite by PID and requires being the leader; `PartyInviteAnswerHandler.cs` confirms the pending invite;
  `PartyParameterHandler.cs` requires being the leader.
- **Bot:** normal, state.

### SEC-46 · Invite to oneself and invite spam
- **Cheating bot:** `PartyInviteRequest` with its own VID and accepts; 50 consecutive invites to the same target.
- **Expected:** self-invite refused; a single pending invite per target, which expires in 10 s.
- **Normal bot:** one invite, one answer.
- **Defense:** S1-10 (PR #9). **Today: should pass already.**
  `src/Libraries/Game.Server/PacketHandlers/Game/Party/PartyInviteHandler.cs` ignores the invite to oneself
  and only sends one pending invite per target (`PartyManager.TryAddPendingInvite`), which expires in 10 s
  (instant stored and checked on the answer). Before S1-10, the self-invite passed and there was no limit
  or expiry.
- **Bot:** normal, state.

### SEC-47 · Kick from another party or by a non-leader
- **Cheating bot:** leader of party A sends `PartyLeave` with the PID of a member of party B; a member
  who is not a leader sends `PartyLeave` with the PID of another member.
- **Expected:** ignored or refused; both parties stay equal.
- **Normal bot:** the leader expels a member of their party; a member leaves by themselves (PID 0).
- **Defense:** already exists (S0-07). **Today: should pass already.**
  `src/Libraries/Game.Server/PacketHandlers/Game/Party/PartyLeaveHandler.cs` checks `MemberIds` and the leader.
- **Bot:** normal, state.

### SEC-48 · Original invite rules
- **Cheating bot:** invite to a player of another empire; with a level difference above 30; with the
  party already at 8; to a target that is already in another party.
- **Expected:** all refused.
- **Normal bot:** invite in the same empire, close level, party with room.
- **Defense:** S1-10 (PR #9). **Today: should pass already.** `src/Libraries/Game.Server/PartyRules.cs`,
  `CheckJoin`, refuses another empire, a level difference above 30, a target already in another party and a party at 8,
  on the invite and again on the acceptance.
- **Bot:** normal, state.

## Guild

### SEC-49 · Forged guild invite and answer
- **Cheating bot:** `GuildInviteIncoming` with the VID of a player of another empire, with its own VID,
  and sent by a member without the `ADD_MEMBER` permission; `GuildInviteResponse` accepting a guild that
  did not invite it.
- **Expected:** everything refused with a message; no guild changed.
- **Normal bot:** the leader invites, the target accepts.
- **Defense:** already exists (S0-07). **Today: should pass already.** In
  `src/Libraries/Game.Server/PacketHandlers/Game/Guild/`: `GuildInviteHandler.cs` checks empire,
  permission and "already in a guild"; `GuildInviteResponseHandler.cs` requires a pending invite for that guild.
- **Bot:** normal, state.

### SEC-50 · Expired guild invite and original blocks
- **Cheating bot:** accepts an invite 11 s after receiving it; invite to a player with a recent
  leave penalty, or with the guild at war.
- **Expected:** refused.
- **Normal bot:** accepts within 10 s.
- **Defense:** S2-07. **Today: fails until S2-07.** The invite stored by `TrackInvite`
  (`src/Libraries/Game.Server/GuildManager.cs`) does not expire and the other conditions are TODO.
- **Bot:** normal, state.

### SEC-51 · Giving or taking leadership in another guild
- **Cheating bot:** leader of guild A sends `GuildMemberMakeLeaderPacket` with the PID of a member of
  guild B (to give leadership) and with the PID of guild B's owner (to take it away).
- **Expected:** refused: the target has to be a member of the same guild; guild B stays equal.
- **Normal bot:** A's leader promotes a member of A.
- **Defense:** P-G. **Today: fails until P-G.** `src/Libraries/Game.Server/GuildManager.cs`, `SetLeaderAsync`,
  updates `GuildMembers` only by `PlayerId`, without filtering by guild, and
  `src/Libraries/Game.Server/PacketHandlers/Game/Guild/GuildMemberMakeLeaderHandler.cs` only compares the target
  with the owner of guild A.
- **Bot:** multi (two guilds), state.

---

## New items

The old P-E became **S1-12** (`persistence-engineer`, done in PR #10): delete the item by instance on
drop **and** ensure the DB row on pickup. It covers SEC-23 and SEC-52.

## Proposals for the backlog (no ID; the `producer` assigns it after the merge)

| Proposal | What is missing | Suggested owner | Scenarios |
|---|---|---|---|
| P-A | Limit of login attempts per connection, account and IP, with a temporary block | security-engineer | SEC-10 |
| P-B | Session token: refuse `TokenLogin` of an account that already has a live session; delete `token:{key}` and `account:token:{account}` at the end of the session, in any phase (accept reuse only within the transition between cores) | security-engineer | SEC-12, SEC-13 |
| P-C | Packet filter by phase in the dispatch (each phase with its own set of handlers, like the original); fits well with S2-03. Keep SEC-07 green | protocol-engineer | SEC-15, SEC-16 |
| P-D | Validation of items on the ground and of interaction: idempotent pickup (marks "picked up"), pickup range, ownership also for gold, drop with count 0, NPC/shop range | gameplay-engineer (with security-engineer) | SEC-17, SEC-18, SEC-21, SEC-26 |
| P-F | Limit of chat and commands per connection; 15 s shout cooldown | security-engineer | SEC-38 |
| P-G | `GuildMemberMakeLeader` only for members of the same guild | gameplay-engineer | SEC-51 |
| P-H | `/reload_perms` only for GM; review the seed that makes PID 1 an operator in production | security-engineer | SEC-40 |

## Summary by state

53 scenarios (SEC-01 to SEC-52, with SEC-14 split into SEC-14a and SEC-14b): **30 should pass already** and
**23 fail** until an item (12 with an item in the BACKLOG, 11 with a proposal). The states of S1-06 (SEC-03, 04, 06
and 07) were adjusted in S1-51; the others were not reviewed.

| State | No. | Scenarios |
|---|---|---|
| Should pass already | 30 | SEC-01, 02, 03, 04, 05, 06, 07, 08, 11, 14a, 16, 19, 20, 22, 23, 24, 25, 27, 28, 29, 33, 35, 39, 41, 45, 46, 47, 48, 49, 52 |
| Fails until S1-01 | 1 | SEC-09 |
| Fails until S1-03 | 1 | SEC-14b |
| Fails until S1-09 | 1 | SEC-36 |
| Fails until S1-11 | 2 | SEC-43, 44 |
| Fails until S2-04 | 4 | SEC-30, 31, 32, 34 |
| Fails until S2-05 | 1 | SEC-37 |
| Fails until S2-06 | 1 | SEC-42 |
| Fails until S2-07 | 1 | SEC-50 |
| Fails until P-A | 1 | SEC-10 |
| Fails until P-B | 2 | SEC-12, 13 |
| Fails until P-C | 1 | SEC-15 |
| Fails until P-D | 4 | SEC-17, 18, 21, 26 |
| Fails until P-F | 1 | SEC-38 |
| Fails until P-G | 1 | SEC-51 |
| Fails until P-H | 1 | SEC-40 |

Scenarios with two defenses (SEC-32: S2-04 and S1-06; SEC-44: S1-11 and S2-04) count once, on the item
that decides the state.

## Suggested implementation order in `Tests/E2E`

1. **With the first bot of S0-04 (normal API), cheap regressions:** SEC-39, 41, 45, 47, 49, 25, 19,
   20, 33, 35. They protect the S0-07 fixes and need nothing special.
2. **Data loss and dupes, as known failures:** SEC-52 and SEC-23 (S1-12, in progress: they are the
   first), SEC-17 and 18 (P-D), SEC-51 (P-G), SEC-13 and 12 (P-B, need two connections),
   SEC-22 and 24. They are the ones that cost the most if they reach a server with players.
3. **When the bot has raw mode:** SEC-01, 02, 05, 08, 16, 29 (pass already) and right after SEC-03,
   04, 06, 07 for S1-06, which is the next network item.
4. **Before each validation item starts:** SEC-27 and 28 before S1-05; SEC-09 before S1-01;
   SEC-30, 31, 32 and 34 before S2-04; SEC-15 with P-C.
5. **With the game rules:** SEC-46 and 48 (S1-10), SEC-43 and 44 (S1-11), SEC-36 (S1-09), SEC-37 (S2-05),
   SEC-42 (S2-06), SEC-50 (S2-07), SEC-38 (P-F), SEC-10 (P-A), SEC-40 (P-H), SEC-14a now and SEC-14b
   when S1-03 comes in.
