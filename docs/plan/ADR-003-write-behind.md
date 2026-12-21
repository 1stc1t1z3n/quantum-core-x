# ADR-003 — Write-behind persistence

Status: **accepted** (December 2026; review of PR #39). Item S1-03; step 2 of the ADR-001 migration plan.
The session, the exit and the warp that use this queue are in [ADR-004](ADR-004-session-and-saving.md).

## Context

- Each item operation (`IItemRepository.SaveItemAsync`/`DeleteItemAsync`) does DB I/O in the handler,
  waiting for the response. With S1-01 the handlers run in the tick: that I/O cannot stay there (rule 2).
- The player (`players`: position, gold, level...) is only saved on exit (`PlayerEntity.OnDespawnAsync`).
  A crash loses the whole session.
- The cache (Valkey) is written before or after the DB depending on the place: after a crash it can be ahead of
  or behind the DB, and login reads the cache first.

## Decision

1. **What is saved:** rows of `items` (per instance, `Guid`), of `players`, the affects, the skills and the quick
   bar (`SaveAffects`, `SaveSkill`, `SaveQuickSlotsCommittedAsync`) and the quest state (`SaveQuestState`, QM-03). Out: guilds and permissions (see "Out").
2. **Snapshot:** an immutable copy at the moment of the request. Item: a `struct` with id, owner, vnum, window,
   position and quantity (no allocation per operation). Player: `PlayerData.Clone()`.
   No version number: the queue is FIFO with a single consumer, and the order of arrival is the version.
3. **Queue:** `WriteBehindQueue` (singleton, `Game.Persistence`), a `Channel<T>` with **one consumer**.
   **It is not bounded**, contrary to what was expected: the writer cannot wait (the tick) nor lose the
   write (that would be a dupe or a loss). The size is controlled at the entrance (rate limiting per connection,
   S1-01/S1-06) and measured: `Pending` and a warning every 10,000 delayed changes.
4. **Coalescing:** the consumer takes up to 256 changes; within the batch the last one per item `Guid` and
   per PID is kept. One batch, one transaction: `DELETE ... WHERE Id IN`, upsert of the items (existing ones are
   updated, the others inserted), `UPDATE` of the players, `COMMIT`.
5. **Order and idempotency:** FIFO and one consumer, so the batches go in in the order of the changes. A
   crash leaves in the DB a **prefix** of the changes: never a change without the previous ones. So there is no
   dupe when an item changes owner between batches: the trade is the same row (`Guid`) with another owner; the drop
   deletes the row and the pickup inserts a new instance (S1-12), always after the `DELETE`. Gold is not an
   item: each gold change immediately puts the player's snapshot in the queue (`AddPoint`/`SetPoint`). Repeating a batch
   (retry) gives the same result: the values are absolute and the keys are the `Guid`/PID.
5a. **Composite unit:** what moves value between the item and gold (buying and selling in the shop) is **one unit**
   (`WriteBehindQueue.BeginUnit`, in `Shop.BuyAsync`/`SellAsync`): the changes made until the end of the `using`,
   also across `await`, enter the queue together and the batch never splits them (the 256 limit only cuts between
   units, so a batch can have 257). Item and gold go in the same transaction or neither does: neither "loses"
   nor "duplicates". The rule from #43 "gold follows the item" is kept for the in-memory state.
5b. **Visible to others = DB first:** what another player sees right away (an item on the ground) only appears after the
   commit. `DeleteItemAsync` and `SaveItemToDatabaseAsync` put it in the queue and wait for the commit of their change
   (they fail if it goes to the dead letter); the drop only puts the item on the ground after that (#43). Inside a
   unit they only join the unit. Gold follows the same rule (`SavePlayerCommittedAsync`, S1-48):
   - `DropGoldAsync` waits for the commit of the lower gold before putting gold on the ground; if it is refused,
     it drops nothing;
   - the gold pickup waits for the commit of the higher gold before taking it off the ground; if it is refused, the
     gold stays on the ground for whoever picks it up.
   A `DeadLetterException` means nothing was written, so the pickup of an item that receives it
   releases the item on the ground. The other exceptions (the cache after the commit) keep it held.
5c. **Warp:** the destination core reads the player from the DB when the client connects again. The exit from the world
   (`World.DespawnPlayerAsync`) saves the player (with the play time), the affects and the skills and waits for the commit,
   which comes after the items already in the queue; the quick bar is saved next and, if it fails, does not prevent the warp. Then
   `Warp` waits for `FlushAsync` and only then issues the session key and sends the packet. If saving the character
   fails, the session closes without `Warp` (ADR-004).
6. **Failures (poisoned batch):** the failed batch is repeated whole up to 5 times, with a wait that doubles from 1 s
   up to 30 s. After that, `SELECT 1` with a 5 s limit:
   - **The DB responds:** the batch is split into its units and each one is tried alone up to 3 times (200 ms,
     1 s, 2 s), so that a passing timeout does not disconnect anyone; a constraint or trigger error
     (`DbUpdateException`) does not wait. The one that keeps failing with the DB responding goes to the **dead letter**: an error log with the changes (ids, vnum, quantity,
     window/position, gold, level, position; nothing secret), the `WriteBehindDeadLetters` counter (meter
     `QuantumCore:Persistence`). The affected players are disconnected (`PlayerDeadLettered`) and nothing else
     from that session is saved, because memory holds the refused change:
     - at the entrance of the queue (`SavePlayer`/`SaveItem`);
     - in the consumer, which discards what those players already had in the queue (including the deletes of their items:
       a delete carries its owner). A unit with one of them is discarded whole and the other players in it go
       to the dead letter too;
     - in the old session: the `PlayerEntity` turns on a flag and stops saving (`PersistAsync`, snapshots).
     The next login does `FlushAsync` (discards what the old session still had in the queue) and only then
     `ForgetDeadLetter`, and reads the player from the DB. The other units carry on.
   - **The DB does not respond:** it is down, it is not poison. The batch waits (backoff up to 30 s) without disconnecting
     anyone and without dropping anything.
   Deleting a character or its items first waits for the queue to drain (`FlushAsync`).
7. **Reading what was written:** the DB reads in the repositories (`GetItemIdsForPlayerAsync`, `GetItemAsync`,
   `GetPlayersAsync`, `GetPlayerAsync`) first wait for `FlushAsync`, which ends when everything that came in
   before is saved. With no pending changes, it waits for nothing.
8. **Player:** snapshot in the tick every `Game:PlayerSnapshotSeconds` (30 s by default; no I/O: it only puts it in the
   queue) and on each gold change. On exit,
   `SetPlayerAsync` puts it in the queue and waits for the commit, as today (the transition between cores does not get worse).
9. **Cache (best effort):** the consumer deletes the keys (`item:{id}`, `player:{pid}`,
   `players:{account}:{slot}`) **before** the transaction and writes them again **after** the commit. If the process
   dies in the middle, the key is missing and the read goes to the DB. A cache failure is logged as a warning and never
   repeats or undoes the batch, nor stops the queue: the DB is the truth (#43). `PlayerManager.SetPlayerAsync` stopped
   writing the player's cache (the queue does it after the commit), so the cache is never ahead of the DB,
   also in a change that went to the dead letter. Character selection reads the player from the DB (after the
   queue), not from the cache: a stale cache brings no rollback or dupe.
10. **Shutdown:** the queue is an `IHostedService` registered before the servers, so it stops after them.
    `StopAsync` closes the entrance and waits for the queue to drain, until the end of the host's shutdown time.
    What is left (DB down) is recorded as critical. `Dispose` without `StopAsync` cuts immediately, like a crash.
11. **What stays the same:** the callers call the same methods (`SaveItemAsync`, `DeleteItemAsync`,
    `PersistAsync`, `SetAsync`, `DestroyAsync`, `SetPlayerAsync`). Only the implementation now puts things in the queue.
    `SaveItemAsync` gives the item its `Guid` right at the request (before it was after the `INSERT`).
12. **Session number (several cores):** `players.SessionNumber` (bigint, 0 by default) counts the selections of the
    character and only `SelectGameCharacterHandler` changes it. The selection does `FlushAsync`, then, in a transaction,
    `UPDATE ... SET SessionNumber = SessionNumber + 1` and reads the number; the character, the items, the affects, the skills
    and the bar are read next. Login does not change it. The number lives outside `PlayerData`: the `PlayerEntity` binds it to
    the `PlayerSession` (a `scoped` service of the scope it already creates) and the `ItemRepository`, the `DbPlayerRepository` and the
    `QuickSlotBar` hand it to the queue on each change, which keeps it in the `Op`'s `Row` field (the size of `Op`
    does not change). Without a session in the scope (a GM command), the owner's last session on this core applies, or 0, which only
    passes on a character never selected; a global "current" number would not do, because a late write from the
    old entity would carry the new one's number. `WriteBatchAsync` checks only once, at the start of the transaction: an
    `UPDATE` with no effect on the rows of the batch's characters (ordered by id) locks them and the selections of other
    cores wait for this commit; then it reads the numbers. Operations with an old number leave before
    coalescing. Only the old unit leaves (a unit with two players is all or nothing; the other player in the unit
    goes to the dead letter, as in 6) and the rest of the batch carries on. A warning log with the id and the two numbers, the counter
    `WriteBehindStaleSessionWrites`, separate from the dead letter. The old session is disconnected (`SessionSuperseded`, which
    also counts after the character commit, unlike a refused bar: it prevents `Warp`) and leaves the
    world without saving. The "dead" state and the events are keyed by (player, number): the refusal of the old one does not block
    the new one. If an attempt of the batch reached the commit and failed, the repeat may be refused without knowing whether the
    first one saved: `WriteOutcomeUnknownException`, which nobody catches to undo in memory (the item stays held).
    The exit (`PersistAsync`, `WarpAsync`) forgets the write unit of the flow that called it. A warp between cores and
    `/phase_select` followed by a new selection save normally: the origin saves everything before the destination selects.
    A character without a row (deleted) has no session: what a core still has of it counts as an old session and is
    refused like the others (without waiting for the foreign key's dead letter), and that session leaves the world.
    Deleting a character (`DeletePlayerAsync`) is refused while there is a session of it on this core (from the selection until the
    end of the scope); on another core the database does not know whether it is in game, but there is one connection per account, so the
    session there has already ended. The client receives only `DeleteCharacterFail`.
    Cost: one `UPDATE` and one `SELECT` per batch. Measured in a local container (MySQL 9.7 and PostgreSQL 18, median of 66
    batches per case, one unit with 1 or 100 player snapshots): MySQL 18.4 to 20.5 ms (1 player) and 27.3 to
    32.2 ms (100); PostgreSQL 4.3 to 5.8 ms (1) and 11.8 to 15.2 ms (100). `ponytail:` if it weighs, a `SELECT ... FOR
    UPDATE` in a single step.

## Guarantee

Killing the process loses the changes not yet saved: the batch in progress (rollback) and those in the queue.
While the DB keeps up with the game, that is at most one batch (256 changes; the consumer saves as soon as there are changes, without waiting for an interval). If the DB does not
keep up, the queue grows (a warning in the log) and the loss in a crash grows with it. There is never a dupe or half a batch.

## Out (for now)

- Guilds and permissions keep direct I/O, outside the queue; the handlers wait for it without stopping the tick. The
  experience donation first saves the player through the queue (ADR-004, point 8).
- The players online at shutdown are saved by the closing of each connection, which the server's `StopAsync` waits for up to
  10 s; what goes beyond that is recorded as a warning.
- The `items:{pid}:{window}` list in the cache was removed (S1-79): login always rebuilt it from the DB, so
  it was only written.
- Trade between players (when it exists) has to be a unit with both players, so the dead letter's discard
  catches it whole.
- `ponytail:` refuse logins and trades above a limit of pending changes (today there is only the warning).
- The upsert also updates the `ItemId` (vnum), for the refine that changes the vnum of the same instance.
- `ponytail:` the periodic snapshot and the handlers both run in the tick, but a handler yields the tick at its
  `await`s; a snapshot requested in the middle of a unit goes in the queue before it.
- `ponytail:` `Warp` drains the whole queue, not just the player's; flush per player if warps wait too much.
- `ponytail:` the inventory moves (`SetPositionAsync`) wait for the commit, as in #43; switch to
  `SaveItemAsync` (without waiting) if latency weighs.
- The "DB down" case (wait without disconnecting) has no automatic test (SQLite does not go down); the poison one does.
- No audit log of trades (agent `persistence-engineer`); it comes with trade between players.
- A fixed batch of 256 in the code.
- The cache pipeline (one trip to Redis per key, twice per batch).
