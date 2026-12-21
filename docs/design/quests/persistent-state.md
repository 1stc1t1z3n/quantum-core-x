# Persistent quest state (QM-03)

Owner: `gameplay-engineer`. Base for QM-04 (events), QM-05 (drops), QM-08 (timers) and QM-09 (server flags).

## What changes for the quest author

```csharp
[Quest("sino_01")]                       // stable id: progress is saved by it, not by the class name
public sealed class RecemChegado(QuestState state, IPlayerEntity player) : Quest(state, player)
{
    ...
    State.SetName("cacar");              // the step the player is on
    var mortos = State.AddFlag("caes", 1);   // counter by name; 0 is the same as "does not exist"
    State.GetFlag("caes");               // 0 if it was never set
    State.TryTransition("cacar", "entregar");   // only passes if it is in "cacar" right now

    // the step, the items, the yang and the experience of the reward: all or nothing, only once
    var r = await CompleteAsync("entregar", "feito",
        new QuestReward(Gold: 1000, Experience: 1000, Items: [new QuestRewardItem(espadaVnum)]));
}
```

- There is nothing to save: each change to the `State` reaches the database through the write queue (write-behind) by itself, and comes back on
  login. A quest can still be just a class with `Init()`.
- `[Quest]` without an id still works, but the state only lives in the session (the quests that already exist
  did not change: `InternalQuest`, `GrandMasterQuest`, `SashQuest`).
- Changing the name or the namespace of the class loses nothing. Changing the **id** does, unless the old one stays in
  `[Quest("new", Aliases = ["old"])]`: a player who only has state under `old` inherits it and the first save
  moves it to `new`.
- A removed quest leaves its rows in the database: nothing deletes or reads them; if it comes back with the same id, the progress comes back.

## Limits (a quest that goes over them has an error: it throws `QuestLimitException` or `ArgumentException`)

| What | Limit |
|---|---|
| Quest id, state name, flag name | 1 to 32 characters of `a-z 0-9 _ .` |
| Flags per quest | 64 |
| Flags per player (all quests) | 256 |
| Value of a flag | `int`; `AddFlag` stops at the `int` limits instead of wrapping around |

`TrySetFlag` returns `false` instead of throwing when the number of flags is exceeded. On read, what does not fit the limits
(a line edited by hand, a lowered limit) is left out with a warning: login never fails because of it.

## How it is saved

- Tables `PlayerQuests` (player, id, state) and `PlayerQuestFlags` (player, id, name, value), with a migration in SQLite,
  MySQL and PostgreSQL. Deleting the character deletes them (cascading foreign key).
- One save is the **whole** state of one quest of one player (`WriteBehindQueue.SaveQuestState`): it is merged per
  player and quest like the affects, what leaves the state leaves the database, and an empty state leaves no rows. It runs on the
  queue's consumer, never on the tick (the tick only puts a copy in the queue).
- The reward uses `BeginUnit` of ADR-003: the new state, the items, the yang and the experience (the player's snapshot)
  go in the same transaction, or none do. If the database refuses, it is a dead letter like the shop's: the player is disconnected and the
  next login reads the database.
- Character session (ADR-004): the save carries the session number like the others, so an old session or a
  deleted character is refused without writing.

## The reward: one single step, no `await` in the middle

`CompleteAsync` does everything it decides and everything it changes in one single synchronous step, like the end of a trade:

1. It refuses before touching anything: the player cannot receive (dead, leaving, in warp, old session or stopped queue:
   `Unavailable`), there is already another reward waiting for the database (`Busy`, so a chained step waits its turn),
   the quest is not in `from` (`WrongState`), the yang would go over the maximum (`TooMuchGold`) or some item does not fit in the bag
   (`NoSpace`, measured by placing in memory, the biggest first, and taking everything out if it fails). Nothing was touched: there is nothing
   to undo.
2. Only then does it change the state, add the items, add the yang and the experience and put **one** unit in the queue (state, items,
   player row). Two answers to the same dialog see the new state: only one gets `Granted`.
3. It waits for the commit with the items held (they cannot be dropped, sold, given or used). Only then does the client see the items and the
   points. If the database refuses, it is the normal dead letter (the session ends, the client saw nothing) and `CompleteAsync` throws
   `DeadLetterException`.
4. The reward describes the items (`QuestRewardItem(vnum, amount)`) and the instances are created on each call: the
   same `QuestReward` serves several players and several times. Sockets and bonuses are not part of it (no quest
   needs them yet).
5. An open trade does not stop it: the trade checks the bag again when it is accepted. The experience goes through `AddPoint`, which
   can show the level-up before the commit; if the database refuses, the session ends and the next login has the old level.

`AddFlag` copies the quest's flags (at most 64 pairs) to the queue on every change. Postponing the copy to once per
tick would need a dirty list per player and a hook in the tick; the cost is the size of the `AffectData`. It stays like this until QM-04
(`kill` events) shows that it weighs.

## Is the current engine good enough? Yes; what stayed and what improved

I did not redo the engine. Quests are C# classes with `Init()`, the dialog (`Text`, `NextAsync`, `ChoiceAsync`) and the NPC
events per player are right for what comes next (QM-04 links the events to the same per-player instance; QM-05 and
QM-08 only need to read and write the `State`). All it lacked was the state, which was half-way there
(`QuestState` empty, "todo load state").

Same for the player: the dialogs, the answers, the continue button, the order of NPC events and the NPC range
(QM-02). Better: each quest has its own flag space (two quests do not step on each other), the new step and the reward of that step
are saved in a single transaction (a failure in the middle does not leave the step taken without the prize nor the prize without the step), renaming the
class does not lose progress, and the reward is not duplicated by two answers in a row.

## Tests

- `Tests/Game.Tests/QuestStateTests.cs`: limits, names, zero removes, `TryTransition`, loading, ids and aliases,
  removed quest, quest without an id.
- `Tests/Game.Tests/QuestStatePersistenceTests.cs` (SQLite, MySQL and PostgreSQL; the last two need Docker and run in
  CI): round trip, replace, delete, aliases, unit with item and yang refused or not, dead letter, deleted
  character, and the property test (memory equal to the database after random operations, also in units).
- `Tests/Game.Tests/ItemDropPersistenceTests.QuestReward.cs`: `CompleteAsync` on the real player (no space, too much yang,
  wrong state, two answers, database refuses, relogin).
- `Tests/E2E/QuestStateTests.cs`: the bot does 3 of 5, leaves, comes back with the right counter, finishes, gets the reward once.
