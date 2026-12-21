# Creating new content: guide and plan

Owner: `tech-lead`. Date: 21 Dec 2026, against `main` at `8ed1e68e`. State: **proposal**.
None of this is implemented, except what section 1 says exists.

It covers equipment, monsters, bosses, metins, maps, NPCs, quests, skills and dungeons, only on the
server and data side.

**Decisions already made:** old-school feel, texts in PT-PT, maximum level 99. The original content stays as
it is and the new content is added on top. The pace of combat and progression does not change without a decision from the project owner.

**Summary:**

- What can already be done with files only: monsters and items that reuse existing behaviors, drops, shops, groups,
  spawn points and maps. But items and monsters live in a binary that cannot be reviewed in a PR.
- Recommendation: **content packs in JSON on top of the base data**, with inheritance, reserved id ranges and
  a validator. Drops, groups, shops and maps keep the text formats the server already reads.
- What dungeons lack is an engine: map instances, entry, phases, doors, bosses with phases, rewards and
  daily limits.
- First proof: "A Adega do Moinho", a two-room dungeon on an existing map (section 6.3).

---

## 1. What exists today

Paths from `src/Libraries/Game.Server/`, unless noted.

### 1.1 Can already be done with files only

| Content | File in the data folder | Proof in the code | Limits |
|---|---|---|---|
| Item (weapon, armor, material) | `item_proto` | `ItemManager.cs`, `LoadAsync` | Compressed and encrypted binary. The repo can only read it |
| Monster, NPC, metin | `mob_proto` | `MonsterManager.cs`, `LoadMobProtoAsync` | Same. The `Folder` has to point to an existing animation folder, otherwise there is a warning (`AnimationManager.cs`) |
| Drops | `common_drop_item.txt`, `etc_drop_item.txt`, `mob_drop_item.txt` | `Services/DropProvider.cs`, `Services/ParserService.cs` | See 1.3 |
| Soul stones of the metins | Configuration `Game:Drops:MetinStones` and `SpiritStones` | `DropProvider.DetermineDropMetinStone` | The list has to be in id order (binary search) |
| Monster groups | `group.txt`, `group_group.txt` | `Services/SpawnGroupProvider.cs` | See 1.3 |
| Spawn points | `maps/<map>/regen.txt`, `npc.txt`, `stone.txt`, `boss.txt` | `Services/SpawnPointProvider.cs` | See 1.3 |
| Map | `atlasinfo.txt`, `maps/<map>/server_attr`, `Town.txt`, configuration `maps` | `Services/AtlasProvider.cs`, `Services/MapAttributeProvider.cs` | The repo reads `server_attr` but does not write it (`Types/Lzo.cs` only decompresses) |
| NPC shop | `shops.tsv`, `shop_items.tsv` | `Shops/TsvShopProvider.cs`, `World/World.cs` (`LoadShops`) | The price comes from the item |
| NPC name per language | `locale/<language>.json` | `Services/NpcTranslationManager.cs` | NPCs only. The other names, the client shows with its own data |
| Random bonuses | `item_attr.txt`, `item_attr_rare.txt` | `PlayerUtils/ItemBonuses.cs` | — |
| Metin that summons monsters | Two fields of the `mob_proto` | `World/AI/StoneBehaviour.cs` | See 1.3 |

A new piece of equipment with bonuses of the already supported types works without code (`PlayerUtils/ItemBonuses.cs`).

### 1.2 Requires code

| Content | Why | Proof |
|---|---|---|
| Quest | It is a C# class with `[Quest]` | `Quest/QuestManager.cs`; state in `docs/design/quests/README.md` |
| Player skill | `skilltable.txt` changes numbers. The id comes from an enum and the list per class is in the code | `Skills/PlayerSkills.cs` (`SkillList`), `UseSkillHandler.cs` |
| Item with its own use | One branch per type in the handler | `PacketHandlers/Game/ItemUseHandler.cs` |
| Different AI | `SimpleBehaviour` and `StoneBehaviour` are chosen in the constructor by type | `World/Entities/MonsterEntity.cs`. The `Behaviour` can already be swapped |
| Boss with phases or special attacks | There is no piece for this. The closest is the metin's health count | `World/AI/StoneBehaviour.cs`, `TookDamage` |
| Timed event | There is `EventSystem`, with no data format. The monsters' damage rate can already be changed by configuration | `src/Core/Core/Event/EventSystem.cs`; `Extensions/GameOptions.cs` (`MobDamageRate`) |

### 1.3 Missing, or wrong, and gets in the way of new content

Read in the code, not executed. Each point needs a test that fails before the fix.

| Missing | Proof |
|---|---|
| **Dungeons and instances.** One map per name and one per position | `World/World.cs`: `_maps`, `_world`, `GetMapAt` |
| **Portals.** The `WARP` and `GOTO` types are spawned on the map and do nothing | They only appear in `World/Map.cs` and `SyncPositionHandler.cs` |
| **Doors.** The `DOOR` type has no behavior and the map attributes do not change | `EEntityType.cs`; `World/Map.cs`, `IsAttr` |
| **Skill damage.** `Damage` only accepts normal hits | `World/Entities/Entity.cs`, `Damage` (`NotImplementedException`); S2-11 |
| **Healing potions.** The handler has no branch for them | `ItemUseHandler.cs` |
| **Monster skills, regeneration, poison and berserk.** The fields are read and never used | `src/CorePluginAPI/Core/Models/MonsterData.cs`: `Skills`, `RegenPercentage`, `Enchantments`, `BerserkPoint`, `SummonId` |
| **Monster attack speed.** Fixed at 2 s | `World/AI/SimpleBehaviour.cs` (`todo use attack speed`) |
| **Reward per group.** XP and ownership of the drops go to whoever lands the last hit | `Entity.cs`, `Damage`; `MonsterEntity.CalculateDrops`; BAL-05 |
| **Quest state.** `main` creates an empty state on each entry | `QuestManager.InitializePlayer`; QM-03 in progress on a branch |
| **Plugins.** There are interfaces, but nothing loads a plugin | `src/CorePluginAPI/PluginTypes/`: `IServiceCollectionPlugin` and others with no users |
| **`Kill` drop.** The draw almost always returns an index outside the list, which throws in the middle of the death. **Do not use until fixed** | `Drops/MonsterDropContainer.cs`, `GetOneIndex` |
| **`Limit` drop.** The group's monster is ignored: it drops from any monster for whoever has the level | `ParserService.ParseMobGroup`; `Extensions/DropExtensions.cs` |
| **Probability in `group_group.txt`.** The comparison is the wrong way round: 30 % spawns 70 % of the time | `World/Map.cs`, `SpawnGroup`. The original draws uniformly and ignores the weight (balance note in the BACKLOG): CT-07 chooses which of the two to follow |
| **Columns of `regen.txt`.** Probability, maximum and the aggressive mark are read and ignored | `World/SpawnPoint.cs`; `ParserService.GetSpawnFromLine` |
| **Metin groups.** It uses the speed fields as a group range (`short`) and leaves the last one out | `StoneBehaviour.Init` |

Startup does not protect the data either:

- A loader that fails only writes an error to the log and the server continues (`GameServer.cs`, `ExecuteAsync`).
- A monster that does not exist in a `regen.txt` throws an exception that prevents startup (`MonsterEntity`, constructor).
- A repeated group replaces the previous one without a warning, and so do two overlapping maps (`World.LoadAsync`).
- A drop of an item that does not exist only warns when it comes up in the draw (`DropProvider`).

---

## 2. Format for new content

### 2.1 Options

| | A. Edit the binary | **B. JSON packs on top of the base** | C. Database tables |
|---|---|---|---|
| Review in a PR | No | **Yes** | Only with an export |
| Original intact | No: mixes everything | **Yes** | Yes |
| Validate without a server | Hard | **Yes** | Needs a DB |
| New code | A writer | **JSON merge and validator** | Migrations on the three providers and an editor |
| Edit in a backoffice | No | Later, generating the same files | Yes |
| Risk | A one-byte error ruins everything | A merge step on startup | Production different from the repo |

**Recommendation: B.** The server already reads JSON with comments (`Shops/JsonNpcShopProvider.cs`), so there are no
new dependencies. The classes `ItemData` and `MonsterData` already exist: the JSON uses their property names.

Only items, monsters, texts and dungeons are JSON. Drops, groups, shops and maps stay in today's formats, also read
from the pack folder. It is not worth inventing a second format for what already works.

### 2.2 A pack

```
content/
  adega/
    pack.json              identification, version, dependencies
    items.json
    monsters.json
    texts/pt-PT.json
    dungeons/adega.json
    mob_drop_item.txt      formats that already exist
    group.txt
    shops.tsv, shop_items.tsv
    refine_proto.txt       item upgrading (S2-39)
    maps/<map>/...
```

`pack.json`:

```jsonc
{
  "id": "adega",
  "format": 1,                 // format version; the server refuses one it does not know
  "version": "1.0.0",          // content version
  "requires": {                // what it uses from the base data: CI validates this without having that data
    "items": [10], "monsters": [101], "maps": ["mapa_exemplo"]
  },
  "dependsOn": []              // other packs
}
```

`monsters.json`, with inheritance:

```jsonc
[
  {
    "id": 45001, "base": 101,          // copies everything from 101 and only changes what is in "set"
    "set": { "Rank": 4, "Level": 18, "Hp": 9000, "DamageRange": [40, 60], "MinGold": 300, "MaxGold": 500 }
  },
  {
    "id": 46001, "base": 101,
    "set": { "Type": 2, "Level": 20, "Hp": 20000 },
    "stoneGroups": [40010, 40011]      // explicit list, instead of the range hidden in the speeds
  }
]
```

`items.json`:

```jsonc
[
  { "id": 61000, "base": 10, "set": { "Limits": [{ "Type": 1, "Value": 15 }], "UpgradeId": 61001, "UpgradeSet": 40001 } },
  { "id": 61001, "base": 61000, "set": { "Values": [0, 0, 0, 22, 28, 3], "UpgradeId": 61002 } }
]
```

`texts/pt-PT.json`:

```json
{ "item.61000.name": "Espada do Moleiro+0", "monster.45001.name": "Rei da Adega", "dungeon.adega.enter": "A porta range." }
```

Rules:

1. **Inheritance of one level at a time.** The base can be from the original or from the pack. Cycles are an error.
2. A list in `set` replaces the whole list. There is no list merging.
3. An id that already exists in the base is an error. The pack **does not change the original**.
4. The drops of a pack only apply to its own monsters. Putting a new drop on an original monster changes the original and
   needs a decision from the owner.
5. A published id is never deleted or changed in meaning: there are items in bags. It is retired with `"retired": true`, which
   stops giving it and keeps the data.
6. The loader builds everything anew on each read and only swaps at the end. `ItemManager.LoadAsync` runs twice
   on startup (also through `DropProvider`).
7. The content version number goes up with each publication. The client needs the same version (2.4).

### 2.3 Id ranges

The technical limits rule:

- **Monsters up to 65,535:** the spawn packet carries the id in 16 bits (`MonsterEntity.ShowEntity`).
- **Visible equipment up to 65,535:** the body parts go in 16 bits (`CharacterInfo.Parts`, `CharacterUpdate.Parts`).
- **Other items:** 32 bits (`SetItem.ItemId`), without that problem.
- **Amount per stack:** up to 255 (`ItemInstance.Count`). The drop cuts the rest without warning.

| Range | Use |
|---|---|
| Monsters 40000–44999 | Common monsters |
| Monsters 45000–45999 | Bosses |
| Monsters 46000–46999 | Metins |
| Monsters 47000–47999 | NPCs, portals and doors |
| Monsters 49000–49999 | Tests; never in production |
| Items 61000–64999 | Equipment, in blocks of 10 (+0 to +9): 400 families |
| Items 200000–298999 | Materials, tickets, chests, consumables |
| Items 299000–299999 | Tests |
| Groups 40000–49999 | Groups and groups of groups |
| Upgrade sets 40000–44999 | `UpgradeSet` (16 bits) |
| Maps `qc_...` | Letters, numbers and `_`: what `atlasinfo.txt` accepts |
| Quests and dungeons | Text of 1 to 32 characters `a-z 0-9 _ .`, the QM-03 rule |

Each pack reserves a block and writes it in `pack.json`. The validator confirms that the ranges are free in the base data
of each server.

New maps take a place of their own in the global coordinates, next to the ones that exist: the grid grows up to the
farthest position (`World.LoadAsync`), and a far-away map wastes memory.

### 2.4 The client

The client needs the same ids, names, sizes, limits and bonuses. So there are not two truths:

- the pack is the single source;
- the validator's tool generates a **stable export** in JSON, with `format`, the content version and only the fields
  that the client shows. Drops, probabilities and dungeon phases **do not leave the server**;
- new fields are only added; changing the meaning of a field raises the `format`;
- the minimum client version (S2-26) goes up with the content, so nobody enters with old data.

Names fit in 24 characters and in code page 1252. The name in the character packet has 25 bytes
(`CharacterInfo.Name`).

---

## 3. Validator and reload

### 3.1 One library, three uses

| Where | What it validates | If it fails |
|---|---|---|
| CI | The packs in the repo, with a test base set and the `requires` list | The PR goes red |
| Command line | Packs against the server's full data | Exit code 1 and the list of errors |
| Startup | The same, in memory | **The server does not start.** Turning off only the pack would leave players' items without data |

CI does not have the base data. So it only validates what the pack declares in `requires`. The full check runs
on startup and before publishing. The pipeline only runs with changes in `src/**`
(`.github/workflows/dotnet-pipeline.yml`): if the packs end up in another folder, the filter is changed.

### 3.2 Rules

**Error** (blocks):

- repeated id, outside the range or already used in the base; inheritance in a cycle; nonexistent `base`;
- unknown field (catches typos) or a value that does not fit the type;
- broken reference: drop, group, member, spawn point, shop, upgrade, door, exit, entry NPC;
- +0 to +9 chain with gaps, with different sizes or that loops back;
- map overlapping another, `server_attr` of the wrong size, spawn point on blocked terrain;
- drop with probability 0 or above the maximum, amount above 255;
- text missing in PT-PT, above the limit or outside code page 1252 (limits in `docs/design/quests/writing-guide.md`);
- dungeon phase without an exit, a door that never opens, a boss that never spawns;
- test range on a production server.

**Warning** (the author justifies it in the PR):

- monster or item outside the budget (5.1);
- gain per hour above the band's ceiling;
- level above 99;
- item that nobody gives, monster that does not spawn, text that nobody uses;
- bonuses above the ceilings: element 20 (`Game:Battle:ElementApplyCap`), class 30 % (BAL-15), sash 20 %.

The report also shows the **real probability**. In a `Drop` group, "100" in the file is 25 % per kill at the same
level difference: the value × 10,000 is compared with 4,000,000 (`DropProvider.CalculateDropPercentages`).

### 3.3 Reload in development

It is feasible for items, monsters, texts, drops, groups and dungeon definitions. GM command, **only in `Development`**:

1. read and validate outside the tick;
2. if there are errors, show them and change nothing;
3. swap all the tables at once inside the tick (`SimulationThread.RunAsync`).

A live monster keeps the old data until it respawns (`MonsterEntity.Proto`). A running dungeon ends with the
definition it started with. Shops are copies made on startup and have to be rebuilt.

Still requiring a restart: new maps, terrain attributes, quests and behaviors in C#.

In production there is no reload: the content changes with the server down and with the client version. Do not use
`SkillManager.ReloadAsync` as a model: it empties the table before reading the new one.

---

## 4. Dungeons

### 4.1 Pieces

| Piece | Does |
|---|---|
| **Template** | The map and the definition in JSON. One per dungeon, loaded on startup |
| **Instance** | A private `Map` of the group, with its entities, phase, doors and clock |
| **Slot** | Links a player (character id) to an instance. Survives the connection changing |
| **Manager** | Creates, updates and closes instances. Lives on the tick |

States: `reserved → open → phase 1..n → completed → closing → closed`.

### 4.2 Default game rules

| Point | Proposal |
|---|---|
| Entry | The leader talks to the NPC. The server checks **everyone**: group, level, ticket, daily limit, distance to the NPC, alive, no trade or shop open. Each member confirms |
| Solo | Allowed if the definition says `minPlayers: 1` |
| Cost | The ticket and the day's entry are spent together, in one write unit, before the transport |
| Daily limit | Counts on entry. Restarts at 06:00 Lisbon time, like the quests (QM-08) |
| Death | Respawns at the start of the phase. The "town" option leaves the dungeon |
| Connection drop | The slot is kept for 3 minutes. Whoever comes back enters the same instance |
| Leaving the group | Leaves the dungeon |
| Time out | Everyone leaves, with no reward. What had already dropped on the ground went to whoever picked it up |
| End | Individual reward in the chest, 60 s to leave, then the server removes everyone |
| Server crash | The instance is lost. The player wakes up at the exit and gets the entry back |

### 4.3 How it fits into the server

**Tick (ADR-001).** Only one thread touches the instances. The manager runs in `World.Update`, after the maps: clocks,
phase condition, creation and closing. No `await` or I/O there. Entry needs to save, so it uses the pattern
of the other actions with a write (`SimulationThread.RunAsync`) and **checks everything again** after each wait.

**Maps.** The instance shares the template's coordinates, because the client knows the maps by position. This clashes
with what exists today:

- `World.SpawnEntity` chooses the map by position. A monster of the instance would spawn on the public map. The destination map
  has to be explicit in every place that creates entities: `Map`, `StoneBehaviour`, GM commands.
- `Map` creates a metric per name in the constructor. With instances it would accumulate metrics; there will be only one, with the total.
- Each `Map` reads its attributes from disk. The instances share those of the template, which do not change.
- On closing, pending events are cancelled (drops, respawns). `EventSystem` walks all of them on each tick.

The rest already helps: attack, target, items on the ground and NPCs look for the entity in `player.Map`, not by position.

**Transport.** Changing map forces the client to connect again (`PlayerEntity.WarpAsync`). The slot stays in the server's
memory, by character id, and entering the world chooses the instance. The decision has to be made **when
loading the character**, because at that point the client already chooses the map to show.

**Saved position.** Inside an instance the **exit** is always saved, never the real position
(`PlayerEntity.SyncPosition` is the single point). Whoever appears on a dungeon map without a slot goes to the exit.

**Doors.** A closed door is a blocked rectangle of the instance, consulted in `Map.IsAttr` and in
`IMovementTerrain.IsWalkable`. It applies to players and monsters. The client receives the door as an entity and blocks too,
but the server rules. **To confirm: how the client handles doors.**

**Saving (ADR-003).** The instance's progress is not saved. What is saved, per player, is the day's entry and the reward,
with the quest state (QM-03): an internal `dungeon` quest with flags per dungeon. It avoids a new table.
The reward is **one write unit per player**. One unit for the whole group would lose everyone's reward if the database refused one player's.
In the same unit as the entry an in-progress entry mark is saved, deleted with the reward or with the exit; when
loading the character, a mark without a slot returns the entry and puts them at the exit.

**Full bag.** The reward stays marked as to be collected and is collected from the NPC. It is never lost nor given twice.

**Between cores.** In the first version the dungeon runs on the same core as the entry map. The group only exists in
the memory of one process (`PartyManager`), so a group does not cross cores. Later (DG-13): shared
group and slot in the common cache, with a short validity and single use.

**Performance.** A limit of instances per core, with a message when it is full. Entities spawn in small batches
per tick. Idle monsters already sleep (S2-02). Goal: 30 instances with 60 monsters and 240 bots without leaving the
ROADMAP tick goals, and benchmarks with no regression above 5 %.

### 4.4 Data or C#

| In data | In C# |
|---|---|
| Entry, limits, time, exit | The engine and each check |
| Phases in sequence | Phases with branches or choices |
| Spawning of groups, doors, messages | Own mechanics (pulling levers in order) |
| Conditions: kill all, kill an id, reach an area, use an item, wait | New conditions |
| Boss: health thresholds that summon groups or change numbers | Attacks with their own design |
| Reward table | The delivery |

**No scripting language.** If a dungeon needs "if" or loops, a C# class with an id is written, like
the quests. That hook is only created when the first dungeon asks for it.

### 4.5 Example definition

```jsonc
{
  "id": "adega", "map": "mapa_exemplo",
  "entry": { "npc": 47001, "minLevel": 15, "maxLevel": 25, "minPlayers": 1, "maxPlayers": 4,
             "ticket": { "item": 200001, "count": 1 }, "perDay": 2 },
  "start": { "x": 120, "y": 80 },
  "exit": { "map": "mapa_exemplo_2", "x": 300, "y": 410 },
  "timeLimitSeconds": 900, "reconnectSeconds": 180,
  "doors": [{ "id": "adega", "monster": 47002, "area": [140, 78, 146, 84] }],
  "phases": [
    { "id": "sala",
      "onStart": [{ "spawn": 40001, "x": 128, "y": 82, "count": 3 }, { "say": "dungeon.adega.enter" }],
      "until": { "killed": "all" },
      "onEnd": [{ "open": "adega" }] },
    { "id": "rei",
      "onStart": [{ "spawnMonster": 45001, "x": 160, "y": 81 }],
      "until": { "killed": 45001 },
      "onEnd": [{ "reward": "bau" }] }
  ],
  "bosses": { "45001": [{ "belowHpPercent": 50, "spawn": 40002, "say": "dungeon.adega.rage" }] },
  "rewards": { "bau": [{ "item": 200010, "count": 2 }, { "item": 61000, "count": 1, "chancePercent": 5 }] }
}
```

A boss threshold fires only once, even if one hit skips several. The reward goes to each present member who
took part, with an individual draw.

---

## 5. Recipes

### 5.1 Balance budget

**Proposed** numbers, for the `balance-designer` to validate with a simulation and the owner to approve. They start from the study in
`docs/design/game-loop-and-balance.md`.

| Measure | Target |
|---|---|
| Values of a piece | Between −5 % and +5 % of the original piece of the same level, slot and upgrade |
| Fixed bonuses | The sum does not go over that of the reference piece. One goes up, another goes down |
| Time to kill, one player of the same level | Common 3–5 s; strong 8–12 s; metin 60–120 s |
| Time to kill a dungeon boss | 90–180 s with the minimum group |
| Damage taken | A normal boss hit takes up to 15 % of health; an announced attack, up to 40 % |
| XP and yang per hour in a dungeon | Up to 1.25 × hunting in the same band, with the wait and the reward included |
| Rare drop | Stated in expected hours until it drops, not only in percentage |

How to compute:

- monster health = target time × the measured damage per second of the reference player;
- value of the drops = Σ (real probability × sale price), per kill and per hour;
- the yang per hour of each band is in section 3.1 of the study (for example, about 135,000 at 71–80).

While skills do not deal damage and potions do not heal (1.3), balance is measured only with normal hits and
**has to be redone** when that comes in.

### 5.2 New equipment

| Step | Who | Output |
|---|---|---|
| 1. Sheet: for whom, level, where it comes from, what it trades off | `game-designer` | Short sheet |
| 2. Values from +0 to +9 and upgrade cost | `balance-designer` | Table with the reference piece |
| 3. Pack: 10 items, texts, upgrade, source | `gameplay-engineer` | PR `feat/...` |
| 4. Tests | `qa-automation` | See below |
| 5. Export and look | `client-engineer` and `art-director` | Piece visible in the client |
| 6. Review | `code-reviewer`, `security-engineer` | Approval |

Headless tests: receive, wear, right bonuses, taking off returns to the previous value, refuse wrong level or class,
upgrade +0 → +1, sell, relog.

- [ ] Block of 10 ids reserved, chain without gaps
- [ ] Values within the budget, or justified
- [ ] Has a source and a sale price
- [ ] Names in PT-PT up to 24 characters
- [ ] The bonuses use types that already count on the server

### 5.3 New monster

| Step | Who | Output |
|---|---|---|
| 1. Role on the map and behavior | `game-designer` | Sheet: aggressive, fearful, melee or ranged |
| 2. Health, damage, defense, XP, yang, drops | `balance-designer` | Table and simulation |
| 3. Pack: monster with `base`, group, spawn, drops, texts | `gameplay-engineer` | PR |
| 4. Tests | `qa-automation` | See below |
| 5. Look | `art-director` | Until it exists, it uses the base's appearance |

Headless tests: spawns, is aggressive at the right distance, dies within the target time with a fixed seed, gives XP and
yang, drops the item with a forced drop, respawns.

- [ ] The animation folder exists (inherited or new): without it movement on the server is wrong
- [ ] The time to kill is measured, not estimated
- [ ] The group and the spawn point do not fall on blocked terrain
- [ ] Does not use fields the server ignores (1.3)

### 5.4 Boss

The same as a monster, plus:

- 2 or 3 phases at most, each with something new that is understood without reading;
- each strong attack is announced beforehand;
- what happens if everyone runs: it goes back to its place and recovers health. **Missing:** today no monster regenerates (CT-10);
  until then the boss comes back with full health, reset on returning to its place (DG-06);
- who is entitled to the reward: in a dungeon, each member; on an open map, see BAL-05.

Tests: each threshold fires once, even with a huge hit; the enrage clock; death in the middle of a phase;
the helpers disappear with the boss.

- [ ] Simulated with 1, with the minimum and with the maximum number of players
- [ ] No spot on the map where it can be hit without taking damage

### 5.5 Metin

The same as a monster with `Type` stone, plus:

- `stoneGroups` with the groups it summons. Each threshold (10 % of health) spawns **all** the groups in the list: count
  the total before choosing;
- soul stone: entry in `Game:Drops:MetinStones`, in id order. The grade's probabilities add up to 100;
- spawn in `stone.txt`, with an interval.

Tests: up to 10 waves in all, without repeating any; the summoned monsters die with the stone; the soul stone drops with a forced
draw; two players at the same time.

- [ ] Total of live monsters per stone below the agreed limit
- [ ] No more than one stone per small hunting zone

### 5.6 Full dungeon

| Step | Who | Output |
|---|---|---|
| 1. Spec: theme, map, rooms, duration, why repeat | `game-designer` | `docs/design/dungeons/<id>.md` |
| 2. Lines and access quest, if any | `quest-designer` | PT-PT texts |
| 3. Budget: gain per hour, daily limit, ticket | `balance-designer` | Table and simulation |
| 4. Monsters, boss and reward | Recipes 5.2 to 5.4 | Pack |
| 5. Definition in JSON | `gameplay-engineer` | PR |
| 6. E2E scenario | `qa-automation` | See below |
| 7. Load | `qa-performance` | Numbers in the PR |
| 8. Abuse review | `security-engineer` | List of attempts |
| 9. Play in the client, with a full group | Project owner | Approval of the pace |

Headless tests:

- [ ] Two bots enter, clear the room, the door opens, kill the boss, each gets their reward, leave
- [ ] Two groups at the same time do not see each other
- [ ] Refusals: level, daily limit, no ticket, member far away, member in a trade; nothing is charged
- [ ] Disconnect and come back in under 3 minutes; and after 3 minutes
- [ ] Time out in the middle of the boss
- [ ] Kill the server midway: everyone wakes up at the exit, with the entry returned
- [ ] Full bag: the reward stays to be collected and is only collected once
- [ ] After closing: zero entities, zero pending events, zero slots

### 5.7 Map, NPC, quest and skill

- **Map:** position in the atlas, attributes, town, spawns. Needs a tool that writes `server_attr`
  from an open format (CT-12), so that the server and the client use the same source.
- **NPC:** monster with `Type` NPC, `npc.txt`, name in `locale/`, shop or quest. It already works with files.
- **Quest:** follows `docs/design/quests/writing-guide.md`. It is C# code with texts kept separate (QM-10).
- **Skill:** no new content is possible before the current ones deal damage (S2-11). The id travels in 8 bits and the
  lists per class are fixed. Changing skills touches the pace of combat: it needs a decision from the owner.

### 5.8 Done means

- [ ] Validator without errors, against the full data
- [ ] Build without warnings and green tests, with the content's E2E scenario
- [ ] Balance numbers in the PR, with the command that produced them
- [ ] PT-PT texts reviewed
- [ ] Client export generated, with the same version
- [ ] Approved by the `code-reviewer`; and by the `security-engineer`, if it gives items or yang
- [ ] Played once in the client

---

## 6. Plan

The ids are suggestions: the `producer` gives the final ones. BACKLOG sizes: S, M, L.

### 6.1 Phase 1: data

| ID | Title | Owner | Size | Depends on | Acceptance criteria |
|---|---|---|---|---|---|
| CT-01 | ADR of the content format: packs, inheritance, ranges, version | tech-lead | S | Decisions of section 7 | ADR accepted, with the options of 2.1 |
| CT-02 | Pack loader: items and monsters with inheritance; drops, groups, shops and spawns read from the pack | gameplay-engineer | M | CT-01 | An inherited test item and monster work in an E2E; without packs, the loaded data is the same as today's |
| CT-03 | Validator: library, command line and CI step | gameplay-engineer (with devops-sre) | M | CT-02 | One test per error rule of 3.2; a broken pack turns CI red with the file and the id |
| CT-04 | Safe startup: a content error prevents startup with a clear message; the base keeps the current behavior | server-core-engineer | S | CT-03 | Test: a missing id at a spawn point gives the file and the line, not a loose exception |
| CT-05 | Pack texts and export for the client, with `format` and version | gameplay-engineer (with protocol-engineer) | S | CT-02 | Export byte-for-byte equal in two runs; without drops or phases; a missing text is an error |
| CT-06 | `/reload_content`, only in `Development` | gameplay-engineer | S | CT-03 | Changes a monster's health without a restart; with an error nothing changes; in production the command does not exist |
| CT-07 | Fix the readers: `Kill`, `Limit`, probability of `group_group.txt`, spawn maximum and probability, metin groups | gameplay-engineer | M | — | One test per point, failing before; the numbers that change in the original game go to the owner before the merge |
| CT-08 | Healing potions | gameplay-engineer | S | — | E2E: drinking heals the right amount and uses one; no dupe with the database refusing |
| CT-09 | Portals and transport areas | gameplay-engineer | M | — | E2E: stepping on the portal changes map; far away it does not; no loop repetition |
| CT-10 | Monsters: regeneration, attack speed, skills and states that the data already has | gameplay-engineer (with balance-designer) | L | S2-11 | One test per field; **changes the original combat: owner's decision first** |
| CT-11 | Budget simulator: time to kill, gain per hour, value of the drops | balance-designer | M | CT-02 | Runs over a pack and writes the table of 5.1; the approved targets stay in the validator as warnings |
| CT-12 | Write `server_attr` from an open format | server-core-engineer | M | — | Round trip equal cell by cell on a test map |

### 6.2 Phase 2: dungeons

| ID | Title | Owner | Size | Depends on | Acceptance criteria |
|---|---|---|---|---|---|
| DG-01 | ADR of the instances: position, slot, saving, cores | tech-lead | S | — | ADR accepted, with section 4.3 |
| DG-02 | Map instances: explicit destination when creating entities, shared attributes, single metric, clean closing | server-core-engineer | M | DG-01 | Two instances of the same map do not see each other; closing leaves zero entities and events; benchmark without regression above 5 % |
| DG-03 | Entry and exit: NPC, checks, group confirmation, ticket, transport | gameplay-engineer | M | DG-02, QM-03 | Entry E2E; each refusal tested without charging |
| DG-04 | Slot, saved position, connection and server drop | persistence-engineer (with gameplay-engineer) | M | DG-03 | E2E: come back within 3 minutes, come back late and kill the server |
| DG-05 | Engine of phases, clocks and doors, from the JSON | gameplay-engineer | M | DG-02, CT-03 | A test definition with each action and condition; the closed door blocks players and monsters |
| DG-06 | Boss with thresholds and return to its place | gameplay-engineer | M | DG-05 | Each threshold only once; helpers cleaned up |
| DG-07 | Daily limit and individual reward, with later collection | gameplay-engineer (with persistence-engineer) | M | DG-03, QM-03, QM-08 | Property-based test: never duplicates or loses; the day changes at 06:00 with a fake clock |
| DG-08 | Headless client: dialogs, map change and chest; full scenario | protocol-engineer (with qa-automation) | M | DG-05, QM-11 | The list of 5.6 runs green |
| DG-09 | Load with instances | qa-performance | S | DG-05 | 30 instances with 240 bots within the tick goals; memory stable after 500 openings and closings |
| DG-10 | Abuse review | security-engineer | S | DG-07 | List of attempts with tests: entering without a slot, repeating the reward, crossing a door |
| DG-13 | Dungeon on another core: shared group and slot in the cache | server-core-engineer | L | DG-04 | E2E with two cores. **Only if one core is not enough** |

### 6.3 First proof: "A Adega do Moinho"

A small dungeon, end to end, with **one** new monster and **one** new piece of equipment.

| | |
|---|---|
| Level and group | 15 to 25, 1 to 4 players, 8 to 12 minutes |
| Map | A small interior that already exists, only as a template: each group has its own copy. No new terrain |
| Room 1 | Three groups of original monsters. The door opens when they all die |
| Room 2 | **Rei da Adega** (new monster, with `base`), who at 50 % summons a group |
| Reward | Existing materials and 5 % of **Espada do Moleiro** (new, +0 to +9) |
| Entry | Cheap ticket at the NPC, 2 times a day |

Why this one: low level is played with normal hits, so it does not wait for skill damage or for the new
art. The monster uses the base's appearance until there is a model. It exercises the whole engine: instance, phase, door, boss,
reward, limit, disconnect/crash.

| ID | Title | Owner | Size | Depends on | Acceptance criteria |
|---|---|---|---|---|---|
| DG-11 | Spec, lines and balance of the Adega | game-designer (with quest-designer and balance-designer) | S | CT-11 | Spec with numbers and the chosen map, approved by the owner |
| DG-12 | Pack of the Adega | gameplay-engineer | M | CT-01 to CT-05, CT-07, CT-08, DG-01 to DG-11 | The list of 5.6 green and 5.8 complete; played by the owner |

After it: a dungeon around level 75, which is where content is missing (BAL-12). That one already needs the skills.

### 6.4 Order

```
CT-07, CT-08            independent: already in progress, outside this plan
CT-01 → CT-02 → CT-03 → CT-04, CT-05, CT-06, CT-11
DG-01 → DG-02 → DG-03 → DG-04, DG-07
              → DG-05 → DG-06, DG-08, DG-09
all of this → DG-10, DG-11 → DG-12
outside the proof: CT-06, CT-09, CT-10, CT-12, DG-13
```

Outside the plan but needed: QM-03 (in progress), QM-08 and QM-11. Item upgrading (S2-39) is already in `main` (PR #237): the
new sword uses the sets of `refine_proto.txt`.

There are **25 tasks** (9 S, 14 M, 2 L). The first proof needs **20** (8 S, 12 M).

---

## 7. Owner's decisions

| # | Decision | Proposal |
|---|---|---|
| 1 | Where the real packs live: in this repo, with rewards and probabilities in plain view, or separately | Examples and tests here; the real content separately |
| 2 | Ceiling of a dungeon's gain against hunting | 1.25 × |
| 3 | Whether the day's entry counts on entry or on finishing | On entry, returned if the server crashes |
| 4 | Entering solo | Yes in the Adega; decide dungeon by dungeon |
| 5 | Fixing the drop and group readers changes what drops and spawns today | Fix, with the numbers in plain view before the merge |
| 6 | Turn on regeneration, skills and states of the original monsters | Yes, but in a separate item and tested in the game |
| 7 | New drops on original monsters | No, except by decision case by case |
| 8 | Rewards tradable or bound to the player | Tradable, with the daily limit holding back abuse |

## 8. To confirm

- The points of 1.3 were read, not executed.
- How the client handles doors and a map reused as a dungeon.
- Whether the ranges of 2.3 are free in each server's data.
- The real cost of 30 instances: only DG-09 will say.
- The numbers of 5.1: they are a starting point, with no simulation done.
