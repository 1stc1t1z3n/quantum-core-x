# Item and yang movement log

It answers two questions: where did this item come from, who held it and where did it end up; and why did this
player's yang change. Backlog item S2-48.

## The log

Two tables in the game database, append only (no code changes or deletes lines, except the retention task below). No
foreign keys: a deleted item and a deleted character keep their trail.

`ItemMovements`

| Column | Meaning |
|---|---|
| `Id` | sequence; the order of the lines is the order in which the database wrote them |
| `At` | date (UTC) of the batch that wrote it |
| `Reason` | reason (table below) |
| `OperationId` | joins the lines of one trade, upgrade, purchase or sale (empty in totals) |
| `ItemId`, `Vnum`, `PreviousVnum` | the item; the previous vnum when the item was turned into another |
| `Count`, `Events` | quantity; number of changes summed (1 in a normal line) |
| `FromPlayerId`, `ToPlayerId` | from whom and to whom; null: from the ground or from nothing / to the ground or to nowhere |
| `RelatedItemId` | the item this one was split from (a stack dropped in part: the line of whoever picks the part up points to the source stack); null in the others |

`YangMovements`: `Id`, `At`, `Reason`, `OperationId`, `PlayerId`, `Delta` (signed), `BalanceAfter`, `Events`.

Each item line says what left an owner and what reached another, so for each item and player what came in minus what
went out is what the database holds. For yang, the starting balance plus the `Delta`s is the balance in the database. A
property test checks both sums with random changes and with a first attempt refused.

## Reasons (fixed numbers, never reused)

| N | Reason | N | Reason |
|---|---|---|---|
| 0 | `Unspecified`: a flow did not say why (a test fails; in production the line is written anyway, with a warning and a counter) | 9 | `Quest` |
| 1 | `PickedUp` | 10 | `GmCommand` |
| 2 | `Dropped` | 11 | `Expired` |
| 3 | `ShopBought` | 12 | `CharacterDeleted` |
| 4 | `ShopSold` | 13 | `StackMerged` (reserved) |
| 5 | `Trade` | 14 | `Destroyed` |
| 6 | `UpgradeSuccess` (an upgrade, and a refine that succeeds) | 16 | `YangPickedUp` (as totals) |
| 7 | `UpgradeFailed` (the destroyed item) | 17 | `YangDropped` |
| 8 | `Used` (as totals; a line with the id if the item has bonuses or sockets, or is a stone, book, polymorph, costume, weapon or armor) | 18 | `PlayerCommand` |

`Used` as totals only holds for plain consumables: a potion, an arrow. Stones, books and items with bonuses or sockets
write a line with the id, because they are what an investigation looks for. Reason 0 is always counted
(`WriteBehindUnspecifiedMovements`) and the log carries a single warning per minute, with how many there were since the
previous one and the last one.

An item that a monster dropped has no lines before its `PickedUp`; one that a player dropped has its `Dropped` before,
because a dropped item keeps its id on the ground.

## The same commit

The log is written **in the transaction of the movement itself**, by the consumer of the write queue
(`WriteBehindQueue`, ADR-003). The consumer already reads the state of the rows it is going to write; it compares it with
each change of the batch, in the order they were made (a drop and a pickup in the same batch are two lines), and adds the
lines to the same `SaveChanges`. Either the change and its line both exist, or neither does: if the database refuses the
line it refuses the batch (dead letter, like any other refusal), and if the process dies halfway the transaction never
reached its commit. Tests: `LineRefused_TheChangeIsNotWrittenEither` (on the three providers) and
`KilledBetweenTheItemAndItsLine_NeitherIsThere`. A repeated batch writes each line once
(`RetriedBatch_WritesEachLineOnce`).

## One single point of passage

Flows do not write lines: they open a `MoveScope.Begin(MoveReason.X)` scope (`CorePluginAPI`) where they start, and the
queue keeps the reason with each change it receives inside it (a pointer; the reasons written as totals share one object,
but changing an `AsyncLocal` always allocates a little, like any change of the execution context). Whoever forgets the
scope does not lose the line: it is written with reason 0, and the tests of each flow (and the E2E) fail on a line with
reason 0. What is not a movement (changing bag slot, equipping, shortcuts) writes no line, whatever the reason. A change
of owner, of quantity, of vnum, appearing and disappearing are worked out by the consumer, not by the flow.

Flows covered (each with a test in `ItemDropPersistenceTests.Movements.cs`):

| Flow | Reason | Where |
|---|---|---|
| drop an item (part or all) and pick it up | `Dropped`, `PickedUp` | `DropItemAsync`, `PickupAsync` |
| drop and pick up yang | `YangDropped`, `YangPickedUp` | `DropGoldAsync`, `PickupAsync` |
| shop: buy, sell | `ShopBought`, `ShopSold` | `Shop.BuyAsync`, `Shop.SellAsync` |
| trade (items and yang of both sides) | `Trade` | `Trade.Complete` |
| upgrade (stone, bonus, sash) | `UpgradeSuccess` | `UseOneOnAsync` |
| refine (success or destruction) | `UpgradeSuccess`, `UpgradeFailed` | `RefineAsync` |
| consumables and arrows | `Used` | `UseAsync`, `UseArrow` |
| quest reward and hand-in | `Quest` | `Quest.CompleteAsync`, `TakeItemAsync` |
| item destroyed by the player | `Destroyed` | `DestroyItemAsync` |
| expired item | `Expired` | `ExpireAsync` |
| GM commands (`/item`, `/gold`, `/give`, `/set`...) | `GmCommand` | `CommandManager.HandleAsync` |
| commands any player may use (`[CommandNoPermission]`) | `PlayerCommand` | `CommandManager.HandleAsync` |
| deleted character | `CharacterDeleted` | `DbPlayerRepository.DeletePlayerAsync` |

`TakeItemAsync` and `DestroyItemAsync` use the scope of whoever calls them (a shop sale, a quest) and only open their own
if there is none. A plugin that gives items or yang outside these flows opens its own scope with its own reason; without
it the line is written with reason 0 (`docs/plugins/QUEBRAS-API.md`).

## Noise and volume

Not worth a line each: the yang of every monster and consumables (potions, arrows). These two reasons (`YangPickedUp`,
`Used`) are written as a **total per player, reason and vnum per minute** (`AggregateWindow`): one line with the sum, the
final balance and `Events` (how many changes). One minute because it is short enough to investigate an incident and it
cuts the lines by tens of times. The cost is that a crash loses the total of the last minute (the change of the item or
of the yang is already in the database, only the total line is missing); when the server stops, the pending totals are
written. Everything else writes one line.

Estimate (not yet built, not measured in production): a player farming for an hour produces about 100 `PickedUp` (one
per valuable item picked up), 20 from the shop, upgrades, trades and drops, 60 yang totals and 30 consumable totals, that
is **about 200 to 250 lines per player and hour** (peaks of 600). With 70 bytes per line and 3 to 4 indexes, about
250 bytes per line in the database: 500 players for 6 hours a day make 3000 player hours, ~750 thousand lines and
~190 MB a day. That is why the retention is configurable.

## Retention and reading

`Movements:RetentionDays` (**0 by default, off**: nothing is deleted). With a value, the `MovementRetentionService` task
deletes the oldest lines in batches of `Movements:BatchSize` (2000) every hour (`Movements:Interval`), never in a single
statement. All the options are in `docs/docs/Configuration/game.md`.

Indexes for the two questions: by item `(ItemId, Id)`; by player and date `(FromPlayerId, At)` and `(ToPlayerId, At)` on
items, `(PlayerId, At)` on yang; `OperationId` to join an operation. There is no index on the date: the retention reads
the oldest lines by id (the key) and deletes the prefix that is older than the limit, so it costs the size of the batch,
never a scan (a line out of order, such as a total that opens a window, goes when the head of the table reaches it). Two
indexes fewer per line written. The migration is `AddMovementLog` on the three providers. Reading is done through
`IMovementRepository` (`GetItemTrailAsync`, `GetPlayerItemMovementsAsync`, `GetYangMovementsAsync`,
`GetOperationAsync`), read only, for the future management API. The tables of sanctions and of the GM command log of
another item are separate, in the auth database.

## Performance

Nothing on the tick besides putting on the queue: the scope is an `AsyncLocal` and the change carries a pointer to the
reason (8 more bytes per change in the queue). The calculation and the lines belong to the consumer, in the same
transaction. The lines of a batch are added in one go (`AddRange`), not one by one. Measurement
(`Measure_TheQueueWithAndWithoutTheLogAsync`, SQLite, 3000 items and 300 players per run, 6 alternating runs, worst case:
every change makes a line, loaded machine): until committed, 0.45 s without the log against 0.9 to 1.3 s with it (2 to
2.8 times; before it was 3 to 4 times, with five indexes per table and one entity at a time). Putting on the queue stays
under 1 µs per operation. In local containers (MySQL 9.7.2 and PostgreSQL 17, the same load, loaded machine): MySQL
3.35 s without the log against 5.8 s with it (1.7 times, about 0.8 ms more per change queued); PostgreSQL 1.08 s against
1.67 s (1.6 times); SQLite 0.63 s against 1.54 s. The absolute cost on MySQL is dominated by the commit of the batch, not
by the lines.

## Drop and pickup in a cycle

A player can drop and pick up the same item `MAX_DROPS_PER_SECOND` (4) times a second: 8 lines a second, about 2 KB/s with
indexes (250 bytes per line), 7 MB an hour and 170 MB a day per account that does it without stopping. The round trips
are not merged: to do it without losing the case of someone else picking the item up, the `Dropped` line would have to
stay held in memory until it is known who picks it up, and a crash in that interval would leave the item deleted without
a line, which is what this log exists to avoid (the line is written in the same transaction as the change). Whoever does
this on purpose also does it between two accounts, and that is never merged. The cost is bounded by the drop limit; the
retention (`Movements:RetentionDays`, off by default) deletes what passes the age, and at start the server warns when a
table passes `Movements:WarnRows` lines (50 million; read from the span of the ids, never with `COUNT`). The cycle is also
a signal for security, which finds it by player and date.

## Left out

- Splitting a stack by dropping part of it: the line of the source item says the quantity that left, and the one of the
  new item (created when someone picks it up) carries `RelatedItemId` with the id of the source. A part nobody picks up
  leaves no line of its own.
- Alerts on this log (sums by type and day) come later.
- The reason `StackMerged` is reserved: the client joining stacks does not yet delete the source stack.
- Pending totals are lost if the process dies without stopping (see above).
