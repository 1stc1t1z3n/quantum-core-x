# ADR-004 — Character session and saving on exit

Status: **accepted** (December 2026; PRs #208 and #210 to #214). Continues [ADR-003](ADR-003-write-behind.md): the write queue
and the session number are described there (points 4 to 6 and 12) and are not repeated here.

## Context

A character has to be, at each moment, in a single session that changes it, and everything that session gains or loses has to be
in the database before another one reads it. The database is the source of truth; the core's memory and the cache can be
behind or ahead of it. Each decision below closes a way for two sessions, or a session and a late
write, to cross.

## Decision

1. **One game connection per account.** A login (`TokenLoginHandler`) closes the account's other connections and waits for them to
   finish (up to 10 s) before loading the characters; if one does not finish, the login is refused.
   - Why: what the old connection saves on exit is already in the DB when the new one reads. It only covers this core's connections;
     between cores the account's current session key applies.
   - Rejected alternative: letting both live and resolving later, which requires reconciling two in-memory states.

2. **Closing saves once.** `Connection.Close` runs `OnCloseAsync` only once, by any path (client,
   handler, command, shutdown), and the exit from the world (`World.DespawnPlayerAsync`) is one per player: whoever requests it
   again gets the same `Task`. If the player is in the world, it saves in one unit the skills, the affects and the player's
   row (with the play time) and waits for the commit; the items were already in the queue, ahead. The quick bar goes
   next, separately. At the end it releases the account, even if saving failed; after a `Warp` is sent, the account key
   stays 30 s waiting for the destination core.
   - Why: two exit saves ran against each other and against the tick.
   - Rejected alternative: saving in every place that closes the connection.

3. **The warp saves before the client receives the `Warp`.** The player leaves the world with the destination as position, and only when
   the character is in the commit and the queue saved what it had pending is the session key issued and the
   packet sent. If saving the character fails or the connection closes, there is no `Warp`, the key does not become valid and the session
   ends. The quick bar is the exception: if only it is refused, it stays in the log and the warp continues.
   - Why: the client connects again right away and the destination core reads the player from the DB.
   - Rejected alternative: sending the `Warp` and saving in parallel (the destination would read the old state).

4. **A single queue for the character's game state.** Player, items, affects, skills and quick bar go through the
   `WriteBehindQueue` (one consumer, batches in order of arrival); the bar no longer uses the cache or a context of its own.
   The character's guild and the dates when it left it or disbanded it are saved directly, outside the queue.
   - Why: a single commit order, so the DB never has a change without the previous ones, except those that were
     refused (dead letter).
   - Rejected alternative: each repository saving with its own `DbContext`, with no order between them.

5. **Session number per character** (ADR-003, point 12). Only the selection raises it; the one that checks is the queue: the queue only saves
   to the DB what comes from the last session. One selection at a time per character on this core, and an already closed connection takes no number.
   - Why: the rule holds with one core or several and does not depend on the cache.
   - Rejected alternative: a lock in the cache per character (the cache can be wiped) or a version per row.

6. **Deleting a character is refused while there is a session of it on this core.** The session counts from when the entity is created until the
   end of its scope; the client receives only `DeleteCharacterFail`. A character without a row counts as an old session: what a
   core still has of it is refused and the session leaves.
   - Why: deleting in the middle would throw away a live session.
   - Rejected alternative: deleting and letting the session fail.

7. **An entity that never enters the world is released.** The map only releases whoever was there. So the connection that
   closes releases the entity without `SpawnedOn` (without saving, the DB is already as it should be), a selection whose connection closed in the meantime
   releases the one it created, and the `PlayerFactory` releases the one that failed to load.
   - Why: the entity holds the scope, the place in the queue and the subscriptions, and it is what prevents deleting the character.
   - Rejected alternative: leaving it to the `Dispose` of the connection's scope.

8. **The experience donation to the guild first saves the player.** The player is saved through the queue (a session that is not
   the current one is refused and the guild receives nothing); then the guild takes the experience in a transaction that reads the guild
   with the current level and experience. What the guild did not take is returned and saved. If the result of the guild's commit
   is not known (`WriteOutcomeUnknownException`), nothing is returned.
   - Why: a crash between the two steps loses the donation, never creates experience.
   - Rejected alternative: guild first (a crash right after duplicated experience), or a single transaction, which
     would leave the player's save outside the queue and the session check.

## Update

The cores all stop and all update at the same time. A new core is not started next to an old one: an old
core neither raises nor carries the session number, and its saves are not checked. The changes to the plugin API
are in `docs/plugins/QUEBRAS-API.md`.

## Consequences

- Each batch save does one more `UPDATE` and one more `SELECT` (measured in ADR-003, point 12).
- A save from a session that is no longer the current one leaves no trace in the DB and ends the session without saving.
- The tests are in `Tests/E2E` and `Tests/Game.Tests` (`SingleSessionTests`, `WarpSaveTests`, `CloseSaveTests`,
  `SessionNumberTests`, `DeleteCharacterTests`, `GuildDonationTests`). With no test of its own: the login refused because the
  old connection did not finish in 10 s, and the cases declared in PR #214.
