# Quests: state of the system

Owner: `quest-designer`. Last review: 20 Dec 2026, against `main` at `origin/main`.

Files in this folder:

- `README.md` (this one): what the quest engine does today, what the client expects and what is missing.
- `writing-guide.md`: tone, PT-PT vocabulary, length of lines and the format of a spec.
- `chain-01-the-village-bell.md`: first original quest chain, levels 1 to 20.
- `items-for-the-producer.md`: the items proposed for the BACKLOG (engine and quests).
- `persistent-state.md`: the quest state (QM-03): API, limits, saving and all-or-nothing reward.

## 1. The engine we have

Quests are **C# classes** compiled into `Game.Server`. There is no Lua and no quest data files.

| Piece | Where | What it does |
|---|---|---|
| `IQuest`, `IQuestManager` | `CorePluginAPI/IQuest.cs`, `IQuestManager.cs` | Contract: `Init()`, `Answer(byte)`, `InitializePlayer`, `RegisterQuest` |
| `QuestManager` | `Game.Server/Quest/QuestManager.cs` | On startup it looks for the classes with `[Quest]`. When a player loads, it creates one instance of each (`player.Quests[className]`) and calls `Init()` |
| `Quest` (base) | `Game.Server/Quest/Quest.cs` | Dialog API: `Text`, `Next`, `ChoiceAsync`, `Done`, `SetSkin`; registers NPC events per player (`RegisterNpcClickEvent`, `RegisterNpcGiveEvent`) |
| `GameEventManager` | `Game.Server/GameEventManager.cs` | Joins the shared events (shops, registered on startup in `World.cs`) with the player's quest ones. With more than one event on the same NPC it shows a choice (`InternalQuest.SelectQuestAsync`) |
| `InternalQuest` | `Game.Server/Quest/InternalQuest.cs` | The only quest with `[Quest]`: it serves the "which of these conversations?" menu |
| `TestQuest` | `Game.Server/Quest/TestQuest.cs` | Example without `[Quest]` (NPC 20354 and 20016). It only runs if registered by hand |
| `LevelUpQuest`, `QuestState` | `Game.Server/Quest/LevelUpQuest.cs`, `CorePluginAPI/Core/Models/QuestState.cs` | Empty classes |
| Packets | `Libraries/QuantumCore.Protocol/Packets/Game/Quest/` | `QuestScript` (GC 0x2D) and `QuestAnswer` (CG 0x1D) |
| Tests | `Tests/Game.Tests/QuestEventTests.cs` | Concurrent loads do not write the shared events and the player is not stuck after logout (S1-23) |

How a dialog runs today: the client clicks an NPC (`ClickNpc`, CG 0x1A) → `ClickNpcHandler` →
`GameEventManager.OnNpcClickAsync(vnum)` → quest callback → `Text(...)` keeps joining lines with
`[ENTER]`, and `Next()` or `ChoiceAsync(...)` sends the `QuestScript` and waits (with a
`TaskCompletionSource`) for the `QuestAnswer`, which the `QuestAnswerHandler` passes to `player.CurrentQuest`.
Handing over an item is the same, through `ItemGive` (CG 0x53) → `OnNpcGiveAsync`.

Rewards have no API of their own, but what is needed already exists: `player.AddPoint(EPoint.EXPERIENCE, n)`,
`player.AddPoint(EPoint.GOLD, n)`, `IItemManager.CreateItem(proto, count)` and `player.Inventory.PlaceItemAsync(item)`.
To choose the skill path there is `PlayerSkills.SetSkillGroup` (the player also does it with `/skillgroup`).

### What it supports and what is missing, by type of quest

| What a typical Metin2 quest needs | Today | Notes |
|---|---|---|
| Dialog with pages and choices | **yes** | `Text`/`Next`/`ChoiceAsync`. The answer is not validated: an answer out of range blows up in `events[selected]` and a `QuestAnswer` with a value > 250 (the original's "continue") is only handled if it is 254 |
| Click an NPC, hand it an item | **yes** | By NPC vnum. The `ItemGiveHandler` does not check range or count and does not take the item: each quest has to do it by hand |
| Conditions of level, class and kingdom | **yes**, in C# | The event's `condition` receives the `IPlayerEntity` (level, job, kingdom) |
| Save the state (step reached, counters) | **yes** (QM-03) | `[Quest("id")]` and `State` (name and flags), saved by the write queue (write-behind); see `persistent-state.md` |
| Flags per player | **yes** (QM-03) | `State.GetFlag`, `SetFlag`, `AddFlag`: up to 64 per quest and 256 per player |
| Server flags (event flags) and per kingdom | **no** | No table, no GM command |
| Kill X of Y | **no** | `MonsterEntity.Die` tells nobody; it has a `todo` for quest drops |
| Quest-only drop | **no** | The same `todo` |
| Go to a place | **no** | There is no area event or arrow on the map (`TargetCreate`) |
| Quest letter and quest window (title, counter, clock) | **no** | `QuestInfo` (GC 81) and `ScriptButton` (CG 66) are missing. **Without the CG 66 handler, a click on a letter closes the connection** (unknown header, as in the original) |
| Login, logout and level-up events | **no** | Only `Init()` exists on load. `LevelUpQuest` is empty |
| Use item, equip, buy in the shop, raise a skill, end of a duel, join a group | **no** | There are no events for any of this |
| Timers (per player and server) | **no** | Nothing runs on the tick for quests |
| Daily and weekly quests | **no** | They need saved state and a reset time |
| Server events (happy hour, OX, event drops) | **no** | They need the server flags and the timers |
| Text with accents | **no** | The serializer writes strings in ASCII (`Libraries/QuantumCore.Protocol/SerializerExtensions.cs`): "Missão" reaches the client as "Miss?o". The European client uses code page 1252 |
| Text box, confirmation, choose an inventory item | **no** | `QuestInputString` (CG 30), `QuestConfirm` (CG 31 / GC 46), `ScriptSelectItem` (CG 114). Chain 01 does not need them |

Risks to keep in mind:

- The dialog callback continues on the thread that completes the `TaskCompletionSource`. With S1-60 the
  handlers run on the tick, and so do the quests: the code of a quest cannot do
  blocking I/O. Rewards go through the inventory and the points, which already use the write queue (S1-03).
- `CurrentQuest` is not cleared when the player closes the window, leaves or opens another dialog. The waiting
  task stays hanging until the next `ChoiceAsync` cancels it.
- The quest name is the class's `FullName`. If we save the state under that name, changing the namespace
  loses the progress: the state should be saved with a stable id (for example `[Quest("sino_01")]`).

### How the original does it (for reference only)

The original (`questmanager.cpp`, `questlua*.cpp`, `.quest` files) compiles each quest to Lua, as
a state machine: `quest X begin`, `state Y begin`, `when <event> with <condition> begin`.
The events most used in Ulthar's quests (our count of the `default`, `dungeon` and `guild` folders):
`kill`, `letter`, `button`/`info`, `target.arrive`, `login`, `use`, `chat` (choice in the NPC menu),
`take` (hand over item), `click`, `enter`, `levelup`, `logout`. Each player's state is kept in
flags (`pc.setqf`, `pc.getqf`) and the server's in event flags (`game.set_event_flag`).

We are not going to copy the format or the Lua engine. The proposal is to keep quests in C#, with the same set
of events and a state with a name and flags, and to put the **texts** outside the code (see item QM-10).

## 2. What the client expects

Structs of the Ulthar SF v2 client (`client_src/source/UserInterface/Packet.h`) and of the original server
(`server_src/src/game/src/packet.h`). The fields are described in words; no code is copied.
Headers in decimal (hexadecimal in parentheses).

| Header | Direction | C++ struct | Fields | Do we have it? |
|---|---|---|---|---|
| 45 (0x2D) | GC | `TPacketGCScript` (`packet_script`) | header; total packet size (2 bytes, includes the 6 of the header); skin (1 byte: 0 no window, 1 normal, 4 scroll, 5 cinematic); text size (2 bytes); then the script text with the tags. The client reads the text by the total size and ignores the text size | yes (`QuestScript`); `SourceSize` is never filled, but the client does not use it |
| 29 (0x1D) | CG | `TPacketCGScriptAnswer` | header; answer (1 byte): option index starting at 0; above 250 means "continue" (the `[NEXT]` button) | yes (`QuestAnswer`) |
| 66 (0x42) | CG | `TPacketCGScriptButton` | header; index (4 bytes): with bit 31 on it is a request for the letter's info, without it it is the click on the letter; during a confirmation it is the timeout | **no** |
| 81 (0x51) | GC | `TPacketGCQuestInfo` (`packet_quest_info`) | header; size (2 bytes); quest index (2 bytes); flags (1 byte) saying which blocks follow, in this order: begin/end (1 byte: 1 creates the letter, 0 deletes it), title (31 bytes, the client treats 28 as the useful maximum), clock name (17 bytes), clock value (4 bytes, seconds), counter name (17 bytes), counter value (4 bytes), icon file (25 bytes). Without the begin/end block it is an update | **no** |
| 125 (0x7D) | GC | `TPacketGCTargetCreate` (in the client `TPacketGCTargetCreateNew`) | header; target id (4 bytes); name (33 bytes); entity VID (4 bytes); type (1 byte: 1 place, 2 character). Sets the arrow and the marker on the minimap | **no** |
| 123 (0x7B) | GC | `TPacketGCTargetUpdate` | header; id; x; y (4 bytes each). **The Ulthar client adds a boolean when `BL_PRIVATESHOP_SEARCH_SYSTEM` is on**: the `client-engineer` confirms it in the build (S0-10) before we implement it | **no** |
| 124 (0x7C) | GC | `TPacketGCTargetDelete` | header; target id (4 bytes) | **no** |
| 115 (0x73) | GC | `TPacketGCNPCPosition` | header; size; number of entries; and per entry: type (1 byte), name (25 bytes), x, y. The NPCs on the big minimap; it is not only for quests, but it helps find them | **no** |
| 30 (0x1E) | CG | `TPacketCGQuestInputString` | header; text (65 bytes) | no (not needed yet) |
| 31 (0x1F) / 46 (0x2E) | CG / GC | `TPacketCGQuestConfirm` / `TPacketGCQuestConfirm` | CG: header, answer (1 byte), PID of whoever asked (4 bytes). GC: header, message (65 bytes), timeout (4 bytes), PID (4 bytes) | no (not needed yet) |
| 114 (0x72) | CG | `TPacketCGScriptSelectItem` | header; selection (4 bytes) | no (not needed yet) |
| 26 (0x1A) | CG | `TPacketCGOnClick` | header; clicked VID | yes (`ClickNpc`) |
| 83 (0x53) | CG | `TPacketCGGiveItem` | header; NPC VID; item position (window and cell); count (1 byte) | yes (`ItemGive`) |

Tags of the script text that the client understands (`PythonEventManager.cpp`): `[ENTER]`, `[NEXT]`, `[DONE]`,
`[QUESTION 1;text|2;text]`, `[DELAY]`, `[COLOR]`, `[WAIT]`, `[CLEAR]`, `[IMAGE]`, `[LETTER]`,
`[INPUT]`, `[SELECT_ITEM]`, `[WINDOW_SIZE]`, `[TEXT_HORIZONTAL_ALIGN_CENTER]`, among others.
**The client does not break lines by itself**: each line ends where the server puts `[ENTER]`. Hence the
limits in `writing-guide.md`.

## 3. What is missing

In order of dependency. The estimates follow the BACKLOG (S ≤ 1 day, M 2–3 days, L 1 week). The
detail and the acceptance criteria are in `items-for-the-producer.md`.

| Proposed ID | Piece | Owner | Est. | Needs |
|---|---|---|---|---|
| QM-01 | Text with accents: packet strings in CP1252 | protocol-engineer | M | — |
| QM-02 | Robust dialog: validate answers, close and clear the dialog, range and item handover validated | gameplay-engineer (with security-engineer) | M | — |
| QM-03 | Persistent state: state with a name and flags per player and per quest, saved in the DB | gameplay-engineer (with persistence-engineer) | M | S1-03 |
| QM-04 | Engine events: kill (with group), login, logout, levelup, use and equip item, buy in the shop, raise skill, end of duel, join a group | gameplay-engineer | M | — |
| QM-05 | Quest drops | gameplay-engineer | S | QM-03, QM-04 |
| QM-06 | Quest letters and window: `QuestInfo` (GC 81) and `ScriptButton` (CG 66) | protocol-engineer (packets) and gameplay-engineer (API) | M | QM-03 |
| QM-07 | Arrows and places: `TargetCreate/Update/Delete` and the "arrived at the place" event | protocol-engineer and gameplay-engineer | M | client confirmation (S0-10) |
| QM-08 | Timers per player and for the server on the tick; daily quests with a reset at 06:00 Lisbon time | gameplay-engineer | M | S1-60, QM-03 |
| QM-09 | Server and per-kingdom flags, with a GM command | gameplay-engineer | S | QM-03 |
| QM-10 | Texts outside the code (one file per quest and per language) and a stable id per quest | gameplay-engineer (tech-lead's decision) | S | — |
| QM-11 | Headless client and E2E: read `QuestScript`/`QuestInfo`, answer and click letters | protocol-engineer (with qa-automation) | S | QM-06 |

Added up: about 3 weeks of work for the `gameplay-engineer` and 1 to 1.5 for the `protocol-engineer`,
some of it in parallel. With QM-01 to QM-05 and QM-10, chain 01 can already be done without letters or arrows (the
player talks to the NPCs in the order the dialog indicates); QM-06 and QM-07 give the full experience;
QM-08 and QM-09 are for the dailies and the events.
