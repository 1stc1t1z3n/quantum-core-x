# Items proposed for the BACKLOG: quests

From the `quest-designer` to the `producer`. The ids `QM-xx` (engine) and `QC-xx` (chain 01) are
provisional: the `producer` gives the sprint ids when putting them in `docs/plan/BACKLOG.md`.
Estimates: S ≤ 1 day, M 2–3 days, L 1 week. The context is in `README.md` and the content of the
quests in `chain-01-the-village-bell.md`.

## Engine

| ID | Title | Owner | Est. | Acceptance criteria (with the E2E scenario) |
|---|---|---|---|---|
| QM-01 | Packet strings in CP1252 instead of ASCII (`Libraries/QuantumCore.Protocol/SerializerExtensions.cs`), in both directions. Today there is no validation of the characters of character and guild names: with CP1252 they start to accept accents, and the `security-engineer` decides whether to limit them to ASCII (similar names, such as "Joao" and "João") | protocol-engineer | M | Byte test in `Tests/Core.Tests`: `QuestScript` with "Missão" has `4D 69 73 73 E3 6F`; `ChatIncoming` with "ação" reads correctly; the existing packet tests stay green. E2E: the bot receives a `QuestScript` with "ç" and "ã" and reads it the same as sent |
| QM-02 | Robust dialog: an answer out of range closes the dialog without an exception; an answer > 250 is "continue", as in the original; `CurrentQuest` and the pending task are cleared on closing, leaving, dying or opening another dialog; only one dialog at a time; range to the NPC on each click and handover; `ItemGive` uses the server's count and the quest takes the item in a single operation | gameplay-engineer (with security-engineer) | M | Tests: `QuestAnswer` 7 on a choice of 2 options does not blow up and closes the window; 255 on a `[NEXT]` continues; logout in the middle of a `ChoiceAsync` does not leave the `PlayerEntity` stuck (as S1-23); a handover at 2,000 units is ignored. E2E: the bot opens a dialog, sends an invalid answer and stays connected |
| QM-03 | Persistent quest state: stable id per quest (`[Quest("sino_01")]`), state with a name, integer flags per player and quest; new table with a migration in the three providers; loaded in the player's `LoadAsync` and saved by the write queue (write-behind, S1-03). Replaces the empty `QuestState` | gameplay-engineer (with persistence-engineer) | M | Tests: set state and flag, new context (relogin), it reads the same; the save does not run on the tick. E2E: the bot advances M1 to step 5 with 5 kills, leaves, enters again and the counter is at 5 |
| QM-04 | Engine events, per player and with a condition: `kill` (monster vnum, for the killer and for group members on the same map within N units), `login`, `logout`, `levelup`, `use` (use item), `equip`, `shop_buy` (after the Yang is debited), `skill_up`, `duel_end` (from `PvpManager.Died`, with winner and loser), `party_join` | gameplay-engineer | M | One test per event, with what fires and what does not fire (e.g. a kill of another vnum does not count; a purchase refused for lack of Yang does not fire). E2E: the bot kills a 101 and the test quest receives the `kill` with the right vnum; a group member next to it too, one at 10,000 units not |
| QM-05 | Quest drops: table per quest and step (monster vnum, item, probability, maximum); only drops for whoever has the step active and with an owner, like the other drops. Closes the `todo` in `MonsterEntity.Die` | gameplay-engineer | S | Tests: without the quest the claw never drops; with the quest and the probability at 100 % it always drops; when the player already has the ones needed it stops dropping. E2E: step 2 of M4 with a forced drop |
| QM-06 | Quest letters and window: packet `QuestInfo` (GC 81, `packet_quest_info`) with begin/end, title, counter and clock; handler of `ScriptButton` (CG 66, `TPacketCGScriptButton`) that opens the letter (bit 31 = information). Without this handler a click on a letter closes the connection | protocol-engineer (packets) and gameplay-engineer (API `SetTitle`, `SetCounter`, `SetClock`, `SendLetter`) | M | Byte tests against the two structs (rule 4), with each combination of flags. E2E: the bot receives the M1 letter on login, sends the `ScriptButton` with its index, receives the `QuestScript` with the text and stays connected |
| QM-07 | Arrows and places: `TargetCreate` (GC 125), `TargetUpdate` (GC 123) and `TargetDelete` (GC 124); "arrived at the place" event (radius around a point, checked in the server's validated movement) | protocol-engineer and gameplay-engineer | M | The `client-engineer` confirms first whether `BL_PRIVATESHOP_SEARCH_SYSTEM` is on in the build (it changes the size of `TargetUpdate`). Byte tests of the three structs. E2E: the bot receives the M1 arrow, walks to the point and receives the `TargetDelete` and the next step |
| QM-08 | Timers on the tick: per player (cancelled on logout) and for the server; configurable daily reset time (`Game:Quests:DailyResetTime`, 06:00 in `Europe/Lisbon` by default), with `TimeProvider` for the tests | gameplay-engineer | M | Depends on S1-60. Tests: a 5 s timer fires once; logout cancels it; reset at 06:00 with the fake `TimeProvider`, also on the summer time change. E2E: the D1 scenario |
| QM-09 | Server and per-kingdom flags (`game_flag`), with a cache, saving through the write queue (write-behind) and the GM command `/eventflag <name> [value]` | gameplay-engineer | S | Tests: adding to a flag from 100 players at the same time gives 100; the value survives a server restart; a normal player gets "no permission" on the command. E2E: step 4 of M7 |
| QM-10 | Texts outside the code: one file per quest and per language (for example `data/quests/pt-PT/sino_01.json`), loaded on startup, with a warning when a key is missing and a check of the limits in `writing-guide.md` (50 characters per line, 28 in the title, 16 in the counter) | gameplay-engineer (the tech-lead decides the format) | S | Tests: the quest shows the text from the file; a 51-character line fails on startup in development and warns in production; swapping the file does not require recompiling |
| QM-11 | Headless client for quests: read `QuestScript` (text and options from the tags) and `QuestInfo`; `AnswerAsync(option)`, `ContinueAsync()`, `ClickLetterAsync(index)`, `GiveItemAsync(npc, item)` | protocol-engineer (with qa-automation) | S | Tests in `Tests/HeadlessClient.Tests` with recorded packets. Done when the QC-xx scenarios are written with this API alone |

Suggested order: QM-01, QM-02, QM-10 and QM-11 now (they depend on nothing); QM-03 after S1-03; QM-04
and QM-05; QM-06 and QM-07 when the client is confirmed; QM-08 after S1-60; QM-09.

Left out until someone needs them: text box (`QuestInputString`, CG 30), confirmation
(`QuestConfirm`, CG 31 / GC 46), choose item (`ScriptSelectItem`, CG 114) and the minimap
`NPCPosition` (GC 115).

## Chain 01 — O Sino da Aldeia

All with owner `gameplay-engineer`; the rewards are agreed with the `balance-designer` before the merge.
The acceptance criteria of each one is the quest's "E2E scenario" in `chain-01-the-village-bell.md`,
running green in `Tests/E2E`, plus the tests of the validations in the "The server validates" section.

| ID | Quest | Est. | Depends on | Acceptance criteria (E2E summary) |
|---|---|---|---|---|
| QC-01 | M1 Recém-Chegado (`sino_01`) | S | QM-01, QM-02, QM-03, QM-04, QM-10, QM-11 | New bot: Capitão → Guarda (5× 27001) → 10 Cães Selvagens → Guarda; XP +1,000, Yang +1,000. Leaving midway keeps the counter |
| QC-02 | M2 Bem Equipado (`sino_02`) | S | QC-01 | Buys a 27001 at 9003, receives and wears the class helmet at 9002; without Yang the step does not advance |
| QC-03 | M3 Os Dois Caminhos (`sino_03`) | S | QC-02 | Chooses the path at 9006 (receives `ChangeSkillGroup`), raises a skill, 15 Lobos; whoever already used `/skillgroup` does not see the choice |
| QC-04 | M4 O Badalo Rachado (`sino_04`) | S | QC-03, QM-05 | Forced drop of 30028, handovers of 3 and of 4 (1 is left), class weapon; two handovers at the same instant deduct once |
| QC-05 | M5 A Pedra Caída (`sino_05`) | S | QC-04 | Two bots in a group destroy an 8002 and both advance; a third outside the group does not |
| QC-06 | M6 A Prova do Capitão (`sino_06`) | S | QC-05 | A finished `/pvp` duel between different accounts counts; between characters of the same account it does not; 20 Lobos Cinza |
| QC-07 | M7 O Sino Volta a Tocar (`sino_07`) | S | QC-06, QM-09 | 15 Lobos Alfa Cinza; another bot on the map receives the bell message; the kingdom flag goes up 1 |
| QC-08 | D1 Ronda ao Anoitecer (`sino_d1`) | S | QC-07, QM-08 | Round done once a day; with the `TimeProvider` after 06:00 Lisbon time it is available again |
| QC-09 | Letters and arrows across the whole chain | S | QC-01 to QC-08, QM-06, QM-07 | Each step shows the letter with the right title and counter and the arrow on the NPC of the player's village, on the three maps |

QC-01 to QC-08 work without letters or arrows (indications by chat message); QC-09 adds them
when QM-06 and QM-07 are done.
