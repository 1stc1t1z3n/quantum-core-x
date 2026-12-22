# Ulthar SF v2 client systems that the server does not have yet

Owner: `game-designer` (with the `producer` for the order and the backlog). Date: 20 Dec 2026.

The client we use (Ulthar SF v2) was built with systems that came after classic Metin2:
elements, sash, costumes, Dragon stones, offline shops, won, etc. Our server implements
almost none of them. This document says, system by system, what the player sees, what the client already does and
expects from the server (packets), the rules of the original server, what we already have, the risks and the effort.

**Sources.** The client source, the original C++ server of this client and the server data are
outside the repo, read-only (`quantum-core-x-recursos/ulthar-sf-v2/extracted/`). By rule 9 of
`CLAUDE.md`, here there are only descriptions in words, tables of fields and formulas written by us.
No code, excerpt or asset was copied.

**Packet conventions.** Structures packed to 1 byte (no padding), little-endian. Sizes
include the header. The client-to-server packets (CG) carry 1 more byte of sequence at the end,
except where said otherwise. `TItemPos` is 3 bytes: window (u8) and cell (u16). Yang in 4 bytes
(`FULL_YANG` is off on both sides). The new headers cited here (0x3A, 0x3C, 0xCD, 0xD1,
0xD3, 0xD7, 0xD8, 0xD9, 0xDA) are free in our `Libraries/QuantumCore.Protocol/Packets/Game`.

**Data.** `item_proto`, `mob_proto`, `item_attr`, `dragon_soul_table.txt`, `blend.txt` and the quests
come from the user's server, not from the repo. When vnums are cited, they are those of Ulthar SF v2, as
an example of what the user's data has to contain.

## Summary

| # | System | Priority | Effort | Owner | Dependencies |
|---|---|---|---|---|---|
| 0 | Base: sockets and bonuses on items, equipment bonus engine | P0 (blocks 1–8) | L | persistence-engineer + gameplay-engineer | — |
| 1 | Element bonuses (attack and resistance) applied to damage | P1 | M | gameplay-engineer | 0; S1-39 (damage formula) |
| 2 | Sash: absorption, combination, cleaning | P1 | L | gameplay-engineer | 0; costume slots (3) |
| 3 | Costumes, weapon costume, mount costume | P2 | M + M | gameplay-engineer | 0 |
| 4 | Dragon stones, including the Mythic grade | P2 | L + M | gameplay-engineer | 0; window 5 |
| 5 | Offline shops and shop search | P3 | L + M | gameplay-engineer | Phase 2 item 1 (private shops); 11 (gift) |
| 6 | Won (cheque) | P3 | M | gameplay-engineer | trades (Phase 2 item 1) |
| 7 | Energy system | P4 | M | gameplay-engineer | 0 |
| 8 | Old pet | P4 | M | gameplay-engineer | 0; quests |
| 9 | Target info (drops) and target HP | quick win | S | gameplay-engineer | — |
| 10 | Shining | client only | S (verification) | client-engineer | 3 (right parts) |
| 11 | Gift system (item box) | with 5 | M | persistence-engineer | — |

Items in `docs/plan/BACKLOG.md` (Phase 2): #0 → F2-01 and F2-02; #1 → F2-03; #2 → F2-04; #3 → F2-05 and
F2-06; #4 → F2-07 and F2-08; #5 → F2-10 and F2-11; #6 → F2-12; #7 → F2-13; #8 → F2-14; #9 → F2-15;
#10 → F2-16; #11 → F2-09. The findings made in passing are S2-16 and S2-17.

### The order requested and what I change

I keep the requested order for the systems, with three adjustments:

1. **I put a common base first (#0).** Today `ItemInstance` has no sockets or bonuses
   (attributes), and the `item_proto` applies do not go into the player's points: `GetPoint` only adds
   affects. Without this, an element bonus on a weapon or a stone does nothing, the sash has nothing to
   absorb and costumes give no bonuses. Doing elements without the base would be work thrown away.
2. **Target info (#9) is a quick win** and depends on nothing: the target HP is already done,
   only the list of drops is missing. It can go into any sprint, in parallel.
3. **Gift (#11) goes with offline shops (#5).** In the original, the yang from sales and the items of
   closed shops go to the gift. Without it, offline shops have nowhere to put the money.

A warning for the PvP reasoning: **on the original server elements only count against monsters**
(player attack against a mob with the element, player resistance against a mob that attacks with
the element). They do not apply in PvP. They stay first because they are cheap after the base, Dragon
stones and many items bring them, and the client already shows them in tooltips: a visible bonus that does
nothing is the worst of both worlds.

## 0. Base: sockets, bonuses and equipment bonus engine

**What is missing.** `ItemInstance` (`CorePluginAPI/Core/Models/ItemInstance.cs`) only has id, owner,
vnum, window, position and amount. `SetItem` (GC 0x15) already has room for 3 sockets and 7 bonuses,
but they go as zero. `PlayerEntity.GetPoint` resolves combat points through the dictionary
`_pointToApply`, which only adds affects (`GetAffectBonus`); from equipment only the movement
speed, the attack speed and the weapon damage are used.

**What is needed.**
- Sockets (3 × i32) and bonuses (7 × {type u8, value i16}) in `ItemInstance`, with a migration, and sent
  in `SetItem` and `ShopItem`.
- An engine that recomputes the player's points from the state (proto applies and bonuses of each
  equipped item, affects), always by full recomputation and never by additions and subtractions. The original
  adds and subtracts and has bugs because of it (double energy, see #7; pet, see #8).
- Load the user's `item_attr` (and `item_attr_rare`) to generate random bonuses on drops and
  on bonus-switch items (Phase 2 item 2 also needs this).

**Risks.** The client never sends bonuses or sockets: everything comes from the server. The migration cannot lose
items (backup and round-trip test).

**Estimate:** L. **Owner:** `persistence-engineer` (model and migration) and `gameplay-engineer` (engine).

## 1. Element bonuses

### For the player
Six elements: **Lightning, Fire, Ice, Wind, Earth and Dark**. Monsters have an attack element
(it shows in the client). The player collects "Strength against X" bonuses (more damage against monsters
of that element) and "Resistance to X" (less damage from monsters that attack with that element), on
items, bonuses and Dragon stones.

### What the client already does and expects
There is no new packet. The client only needs the right apply types and point indexes:

| Apply (item/bonus) | No. | Point (in `CharacterPoints`) | No. |
|---|---|---|---|
| RESIST_FIRE | 35 | RESIST_FIRE | 75 |
| RESIST_ELEC | 36 | RESIST_ELEC | 76 |
| RESIST_WIND | 38 | RESIST_WIND | 78 |
| RESIST_ICE | 87 | RESIST_ICE | 133 |
| RESIST_EARTH | 88 | RESIST_EARTH | 134 |
| RESIST_DARK | 89 | RESIST_DARK | 135 |
| ATTBONUS_STONE | 92 | ATTBONUS_STONE | 138 |
| ATTBONUS_BOSS | 93 | ATTBONUS_BOSS | 139 |
| ATTBONUS_ELEC | 94 | ATTBONUS_ELEC | 140 |
| ATTBONUS_FIRE | 95 | ATTBONUS_FIRE (the old, race one) | 50 |
| ATTBONUS_ICE | 96 | ATTBONUS_ICE (the old, race one) | 51 |
| ATTBONUS_WIND | 97 | ATTBONUS_WIND | 141 |
| ATTBONUS_EARTH | 98 | ATTBONUS_EARTH | 142 |
| ATTBONUS_DARK | 99 | ATTBONUS_DARK | 143 |

- The points go in `CharacterPoints` (GC 0x10, 255 × u32, already exists) and in changes with
  `CharacterPointChange` (GC 0x11).
- Monsters carry the element in the race flags of the `mob_proto`: bits 11 to 16 (`ATT_ELEC`,
  `ATT_FIRE`, `ATT_ICE`, `ATT_WIND`, `ATT_EARTH`, `ATT_DARK`). Bits 17 to 20 exist in the original's
  enum but nobody uses them.
- Note: in the client's applies enum, 75 to 77 are in another order (it only affects the tooltips of those three,
  which we do not use). From 78 up it matches the server.

### Rules of the original server
All in the attack bonus calculation, after the base attack and before the defense:

1. **Player against monster.** The original walks an "else" chain: if the monster has the flag
   `ATT_ELEC`, it adds `attack × ATTBONUS_ELEC / 100`; else, if it has `ATT_WIND`, it uses wind; else
   earth; else dark; only if it has none of these does the race bonus apply (animal, undead,
   devil, human, orc, esoteric, insect, fire, ice, desert, tree). Fire and Ice use the old points
   50 and 51 and are triggered by the **race** flags `FIRE`/`ICE` (bits 7 and 8), not by
   `ATT_FIRE`/`ATT_ICE`.
   After that the bonus against monsters (`ATTBONUS_MONSTER`), against metins (`ATTBONUS_STONE`,
   if it is a stone) and against bosses (`ATTBONUS_BOSS`, if it is a boss and not a stone) is always added. Each step is an integer and
   multiplies the value already accumulated.
2. **Monster against player.** If the monster has an `ATT_x` flag, the damage drops by
   `damage × 30 × RESIST_x / 10000`, that is, **each point of resistance is worth 0.3 %** (50 %
   fire resistance takes 15 % off the damage of a fire mob). It is also an "else" chain (a single
   element per mob), in the order Lightning, Fire, Ice, Wind, Earth, Dark.
3. **Skills against monsters.** A skill with the wind, lightning or fire flag loses
   `RESIST_x` % of the damage against an NPC, with the resistance from the `mob_proto` (11 resistances:
   sword, two-hand, dagger, bell, fan, bow, fire, lightning, magic, wind, poison; there is no ice,
   earth or dark on mobs).
4. **PvP:** no element bonus or resistance applies.

**Decision (Hélder, 2026-12-20): same as the original in everything.** The game stays as close as possible
to the original, so the two proposals this section made (element and race adding up; Fire and Ice
by the `ATT_FIRE`/`ATT_ICE` flags) were dropped. The server follows rules 1 to 4 above to the letter:
- **Element or race, never both.** A single "else" chain, in the order Lightning, Wind, Earth,
  Dark, animal, undead, devil, human, orc, esoteric, insect, fire, ice, desert, tree. A
  Lightning mob that is also an animal gets only the Lightning bonus, even if the player has
  none. Example: attack 1000 with 20 % against Lightning and 20 % against animals gives 1200 against a
  Lightning animal (before, adding up, it gave 1440).
- **`ATT_FIRE` and `ATT_ICE` give no attack bonus.** Points 50 and 51 only count against mobs with
  the old race flags `FIRE`/`ICE`. The two flags still apply to the player's
  resistance (rule 2). An `ATT_FIRE` mob that is an animal gets the bonus against animals.
- **No cap in the calculation.** The original does not limit any of these points on the hit. The
  `Game:Battle:ElementApplyCap` (20 by default) only warns on startup about an `item_proto` above the
  cap (see Risks).
- Each step is an integer and truncates as in C, over the value already accumulated.
- PvP without elements, as in the original (PvP bonuses are still class and human).
- Only the marriage bonuses at the start of `CalcAttBonus` are left out, because there is no marriage yet.

### What already exists in QuantumCore
- `EApplyType` goes up to 91 (`ANTI_PENETRATE_PCT`): **92 to 99 are missing**.
- `EPoint` has 133 to 137 and the 43 to 58 of race, but **138 to 143 are missing**.
- `_pointToApply` in `PlayerEntity` already links the resistances 75–78 and 133–135, but only to affects.
- `ERaceFlags` has bits 0 to 16 (includes `ATTACK_ELEC`…`ATTACK_DARK`); 17 to 20 are missing, which are not
  needed.
- `Entity.CalculateAttackBonus` is an empty skeleton ("todo" for races, classes and elements). The
  class and weapon resistances do not apply either. S1-39 already touches the damage formula.

### Risks (rule 3)
The client sends no element value: the server computes everything from the equipment and the
`mob_proto`. The risk is data: an `item_proto` or `item_attr` with absurd values. Limit the
values to the `item_attr` maximum when generating bonuses and log warnings on startup if a proto
has an element apply above a configured cap.

### Data
`item_proto` (applies 92–99 on weapons, armors and stones), `item_attr`/`item_attr_rare` (rows
of the new applies, if the user wants them to be drawn as random bonuses), `mob_proto` (`ATT_x`
flags and resistances), `dragon_soul_table.txt` (the Earth, Lightning and Dark stones give
`RESIST_x` and `ATTBONUS_x` of 10).

### Estimate and owner
**M** after the base (#0). Owner: `gameplay-engineer`. The same item closes the rest of
`CalculateAttackBonus` (races, classes, class resistances), which is the same function.

## 2. Sash

### For the player
The sash is a costume worn in its own slot. It absorbs a percentage of the values and bonuses of
a weapon or an armor, which is destroyed in the absorption. Two sashes of the same grade combine to
go up a grade; at grade 4, combining raises the percentage up to 25 %. A scroll cleans the absorption.

### What the client already does and expects

**Slot and appearance.**
- Sash costume slot: **equipment position 21** (cell 180 + 21 = 201). Costumes are at
  19 (body), 20 (hair), 21 (sash), 22 (weapon), 23 (mount); rings at 24/25 and belt at 26.
- Item subtype: `COSTUME_SASH = 2` (type `COSTUME = 28`).
- The appearance goes in the **5th part** of the character packets (`CharacterInfo` 0x88,
  `CharacterUpdate` 0x13 and character list). Value: vnum − 85000, plus 1000 if the absorption is
  19 % or more (bigger visual effect); 0 without a sash. The client adds the 85000 back.

**Window packet** (the same struct in both directions): `TPacketSash`, header **CG 211 (0xD3)**
and **GC 215 (0xD7)**, **23 bytes** (the CG carries the sequence byte on top).

| Offset | Type | Size | Field | Meaning |
|---|---|---|---|---|
| 0 | u8 | 1 | header | 0xD3 (CG) or 0xD7 (GC) |
| 1 | u8 | 1 | subheader | see table below |
| 2 | u8 (bool) | 1 | bWindow | 1 = combination window, 0 = absorption window |
| 3 | u32 | 4 | dwPrice | cost in yang shown (GC) |
| 7 | u8 | 1 | bPos | window slot: 0 or 1; 255 = "first free" (CG ADD) |
| 8 | u8 | 1 | tPos.window | window of the item in the inventory |
| 9 | u16 | 2 | tPos.cell | cell of the item |
| 11 | u32 | 4 | dwItemVnum | vnum of the predicted result (GC ADDED) |
| 15 | u32 | 4 | dwMinAbs | minimum absorption of the result |
| 19 | u32 | 4 | dwMaxAbs | maximum absorption; in REFINED, 100 = success and 0 = failure (combination), 1 = absorption done |

| Direction | Sub | Name | Use |
|---|---|---|---|
| GC | 0 | OPEN | opens the window (bWindow says which) |
| GC | 1 | CLOSE | closes |
| GC | 2 | ADDED | material accepted: bPos, tPos, price and predicted result |
| GC | 3 | REMOVED | material removed; if bPos = 0, both leave |
| GC | 4 | REFINED | result of the operation |
| CG | 0 | CLOSE | the player closes |
| CG | 1 | ADD | puts the item at tPos in slot bPos |
| CG | 2 | REMOVE | takes slot bPos out |
| CG | 3 | REFINE | executes |

The window is opened by the server (in the original, a quest of NPC 20406 calls "open sash" with
combination or absorption). The client does not open the window by itself.

### Rules of the original server

**Grades and initial absorption** (the grade is in VALUE0 of the proto; in Ulthar, vnums 85001–85019).
The absorption goes in socket 0 and the vnum of the absorbed item in socket 1.

| Grade | Absorption on creation | Combination price | Combination success | Result |
|---|---|---|---|---|
| 1 | 1 % | 100,000 | 80 % | grade 2 (vnum + 1), 5 % |
| 2 | 5 % | 200,000 | 70 % | grade 3, 10 % |
| 3 | 10 % | 300,000 | 50 % | grade 4, random from 12 % to 19 % |
| 4 | 11 % to 19 % (random) | 500,000 | 30 % | same vnum, random between current + 1 and min(current + 5, 25) |

**Combination.** Two sash items of the same grade; the second has to have the first's grade, and neither can
already be at 25 %. The price is charged in both cases.
- Success: creates the result item, copies the bonuses and the absorbed item from the **first** sash, destroys
  both and puts the new one in the first's cell.
- Failure: destroys only the **second**; the first stays the same.

**Absorption.** Slot 0: a sash with no absorption done (socket 1 at 0). Slot 1: a weapon or a body
armor. It copies the item's bonuses to the sash (negative ones become 0), stores the item's vnum in socket 1
and destroys the item. **In the original it costs no yang** (the price goes in the packet, but is not charged).

**What the sash gives** (computed from the proto of the absorbed item, each value
rounded half up and, if the original was positive, never below 1):
- Absorbed weapon: attack = (the larger of min/max damage + refine bonus) × absorption %, plus 1;
  magic attack = (the larger of the magic ones + refine) × absorption %, plus 1.
- Absorbed armor: defense = (base defense + 2 × refine) × absorption %, plus 1; magic defense =
  magic base × absorption %, plus 1.
- Each positive apply of the absorbed proto × absorption % (negative ones do not pass).
- Each bonus stored on the sash × absorption %.
- The applies of the sash's own proto do not count.

**Cleaning.** A use item of subtype "detachment" with VALUE0 = 7 (in Ulthar, vnum 85009, subtype `USE_DETACHMENT`), used
on the sash, erases the 7 bonuses and the absorbed item; uses up 1 scroll. The absorption % stays.

**Blocks.** With the window open, items cannot be touched (no trade, shop, storage), the
other window cannot be opened, and the window closes on death. Locked items, equipped ones, on the belt or Dragon stones
do not go in. Requests are ignored while the player is in a quest.

### What already exists in QuantumCore
- `CharacterInfo` and `CharacterUpdate` already have 5 parts; the `Character` (list) has `SashPart`. The 5th
  part always goes as 0.
- Missing are slot 21 in `EquipmentSlot`, the subtype `COSTUME_SASH` in `EItemSubtype`, the packets
  0xD3/0xD7 and all the logic. Sockets and bonuses depend on the base (#0).

### Risks (rule 3) and bugs of the original not to copy
- **Validate everything on REFINE, not only on ADD.** Between ADD and REFINE the item may have changed. Store the
  item id (not the cell) and, on REFINE, confirm that it is still in the player's inventory, in the same
  cell, not equipped, locked or in a trade.
- In the original, the check "slot 0 is a sash" in the absorption is overwritten by the next one (only that of
  slot 1 counts). Check both.
- In the original, cleaning accepts any item whose **subtype** is 2 (for example a bow, which is a
  weapon of subtype 2) if socket 1 is not 0, and erases its bonuses and the stone. Require the costume type **and**
  the sash subtype.
- Yang: check and charge in the same tick operation, before creating the item; the draw is the server's.
- A player with the window open cannot drop, sell, trade or equip the materials (the item
  stays locked until it closes).
- Log each combination and absorption (Phase 3 audit): items destroyed, created, yang.

### Data
`item_proto`: the sashes (`COSTUME`/`COSTUME_SASH`, grade in VALUE0), the chain vnum → vnum + 1 between
grades, the cleaning scroll (VALUE0 = 7). Quest/NPC that opens the window (in Ulthar, 20406).

### Estimate and owner
**L.** Owner: `gameplay-engineer` (the `protocol-engineer` reviews the byte tests). Depends on #0 and on the
costume slot.

## 3. Costumes, weapon costume and mount costume

### For the player
The costume changes the appearance of the body, hair or weapon without taking off the real equipment. Costumes
also give bonuses (proto applies and random bonuses). The mount costume makes an animal follow the
player and, with `/ride`, mounts it with the item's bonuses.

### What the client already does and expects
There are no packets of their own: only the parts and the mount's vnum.

| Part (`awPart`) | Value |
|---|---|
| 0 body | vnum of the body costume, if there is one; otherwise that of the armor |
| 1 weapon | vnum of the weapon costume, if there is one; otherwise that of the weapon |
| 2 head | 0 |
| 3 hair | **VALUE3 of the hair proto** (the shape), not the vnum |
| 4 sash | see #2 |

- `CharacterInfo` (0x88, 56 bytes) and `CharacterUpdate` (0x13, 41 bytes) end with
  `dwMountVnum` (u32): vnum of the mounted mob or 0. They already exist in our repo.
- Slots: body 19, hair 20, weapon 22, mount 23 (cells 199, 200, 202, 203). Subtypes: body 0,
  hair 1, weapon 3, mount 4.
- The client decides the weapon costume's hand by VALUE3 (bow on the left, dagger and fan on both).

### Rules of the original server
- **Bonuses:** proto applies and item bonuses count as on any equipment. On creation, a body,
  hair or weapon costume can receive random bonuses from the body, head and weapon sets; the
  mount does not. Apply 84 (`COSTUME_ATTR_BONUS`) gives N % over the sum of the bonuses of the body,
  hair, weapon and mount costumes.
- **Switching costume bonuses is blocked** (the bonus-switch and bonus-add items refuse costumes).
- **Duration:** by the proto's limits: real time since creation, real time since first use
  (socket 0 = end, socket 1 = number of uses) or only while worn. On expiring, the item is destroyed.
- **Weapon costume:** can only be worn with an equipped weapon **of the same subtype** (VALUE3 of the costume = the
  weapon's subtype: sword 0, dagger 1, bow 2, two-hand 3, bell 4, fan 5). With the costume worn the weapon cannot be
  swapped or removed (except arrows). That way the appearance is never wrong.
- **Mount:** VALUE1 of the proto = mob vnum. When worn, a follower mob appears ("Owner - Name") that
  follows the owner (at 4500 it teleports, above 300 it approaches to 200). `/ride` makes the
  follower disappear and applies two affects (221 mount, with point 109 = the mob's vnum, and 533 mount
  bonus, one per proto apply), with the item's remaining duration. Mounting and dismounting sends the whole
  character again to the neighbors with the `dwMountVnum`. Blocked on the OX map (113), in an arena and
  when polymorphed; on login the mount affects are cleared and the follower comes back.
- `/costume` lists the costumes; `/costume b` takes off the body one and `/costume m` the mount one.

### What already exists in QuantumCore
- Body and hair costumes: slots 19 and 20, by subtype (`ItemExtensions.GetWearSlot`, `Equipment`).
- The parts sent only use the real armor and weapon: **the body costume does not show**, the
  weapon costume does not exist and the hair is computed from the vnum with fixed offsets
  (`GetHairPartOffsetForClient`), not from VALUE3 (to confirm with the user's `item_proto`: the
  45xxx costume hairs give 0). `MountVnum` is never filled in.
- Missing are slots 21–26, subtypes 2–4, the weapon costume rules, the mount, the duration by socket
  and the bonuses (they depend on #0).

### Risks (rule 3) and bugs of the original
- The mount's mob vnum comes from the proto, never from the client.
- In the original the use event of the mount item also fires with bells and shoes (it only tests the
  subtype 4, not the type) and some `/ride` guards use the wrong condition. Test type and subtype.
- Expiry on the tick, not in a separate timer (rule 1).
- Rate limit on `/ride` (a full respawn to the neighbors is expensive).

### Data
`item_proto` (costumes type 28 with subtypes 0–4, VALUE3 of the hair and the weapon, VALUE1 of the mount,
time limits), `item_attr` (body, head and weapon sets), `mob_proto` (mount mobs).

### Estimate and owner
**M** (costumes and weapon) + **M** (mount). Owner: `gameplay-engineer`.

## 4. Dragon stones (Dragon Soul), with the Mythic grade

### For the player
Six types of stone (Diamond, Ruby, Jade, Sapphire, Garnet, Onyx), each with a grade (Normal,
Bright, Rare, Ancient, Legendary, **Mythic**), step (1 to 5) and refinement (+0 to +6). They fit into
one of two decks of 6 slots; the active deck gives the bonuses and uses up the stones' time. An alchemist refines
grade, step and strength.

### What the client already does and expects

**Cells.**

| Zone | Window | Cells |
|---|---|---|
| Deck 0 equipped | equipment | 212–217 (equipment position 32–37) |
| Deck 1 equipped | equipment | 218–223 (38–43) |
| Stone inventory | `DRAGON_SOUL_INVENTORY` = 5 | 0–1151 (6 types × 6 grades × 32; without Mythic it would be 960) |

The cell of the equipped slot is 212 + 6 × deck + subtype (0 to 5); a stone only goes into the slot of its
subtype. In the inventory, each (type, grade) has a box of 32 cells (8 × 4).

**Refining** — CG **205 (0xCD)** `TPacketCGDragonSoulRefine`, **47 bytes, no sequence byte**
(to confirm in the S0-02 capture):

| Offset | Type | Size | Field |
|---|---|---|---|
| 0 | u8 | 1 | header 0xCD |
| 1 | u8 | 1 | subtype: 1 close, 2 grade, 3 step, 4 strength |
| 2 | TItemPos × 15 | 45 | materials grid; empty ones = (1, 0xFFFF) |

GC **209 (0xD1)** `TPacketGCDragonSoulRefine`, **5 bytes**:

| Offset | Type | Size | Field |
|---|---|---|---|
| 0 | u8 | 1 | header 0xD1 |
| 1 | u8 | 1 | subtype: 0 open, 5 failed, 6 already at maximum, 7 invalid material, 8 no yang, 9 too little material, 10 too much material, 11 success |
| 2 | u8 | 1 | result window |
| 3 | u16 | 2 | result cell |

Packets that already exist and are useful: `ItemMove` (equip and remove), `ItemUse`, `SetItem` (with window 5),
`AffectAdd`/`AffectRemove`. Missing is **`ItemUseToItem` CG 60 (0x3C)**, 7 bytes (header, cell of the item
used, cell of the target), to recharge and extract. Activating and deactivating the deck is by chat command:
`/dragon_soul a 0|1` and `/dragon_soul d`.

### Rules of the original server
- **Vnum:** type × 10000 + grade × 1000 + step × 100 + strength × 10 (types 11 to 16). The proto covers
  ranges of 100 vnums.
- **Bonuses:** slots 0–2 are basic bonuses (amount by grade) and 3–5 additional (random),
  with value = table base × weight(grade, step, strength) / 100. When raising the strength, the types stay and
  only the values change. The stones do not use proto applies: the bonuses are the attributes.
- **Qualification:** affect 540 (infinite), given by a quest at the alchemist (NPC 20001), level 30 and
  10 stones 30270. Active deck: affect 541 or 542.
- **Time:** socket 0 = seconds remaining; it only runs down with the stone in the active deck; at 0 it deactivates (does not
  destroy). Full duration: Normal 24 h, Bright 12 h, Rare 8 h, Ancient 6 h, Legendary 4 h,
  **Mythic 24 h** (it is like that in the data). Recharge with the Dragon hearts (100000 to 100002: a
  percentage of the socket, 50 % or 30,000 s), without going over the full duration.
- **Refine grade:** 2 equal stones (type and grade), fee of 30,000 to 150,000; 50 % to go up. The
  Legendary can go up to **Mythic**; the Mythic does not go up. The result is a new stone (step 0, strength
  0, full time).
- **Refine step:** 2 equal stones, fee of 20,000 to 50,000, 50 %.
- **Refine strength:** 1 stone + 1 material (100300, 100400, 100500), fee of 10,000 to 30,000.
  Chance of +0 → +1 of 100 %, going down to 20/22/30 % for +5 → +6 depending on the material. Failing
  lowers 1 level, or destroys the stone if it was at +0.
- **Taking a stone out of the deck:** it may destroy it (keep chance: Normal 50 %, Bright 40 %, Rare and Ancient
  30 %, Legendary and Mythic 100 %); extractor 100100 improves it by 10 %. Failure gives the by-product 30270.
- **Mythic:** only adds a grade (inventory of 1152 cells) and the Mythic rows/columns in the
  tables; the maximum weight goes from 120 (Legendary) to 160.

### What already exists in QuantumCore
Nothing of the system. `WindowType` only has 0, 1 and 2 (5 is missing); `EItemType` has no `DS` (29),
`SPECIAL_DS` (30) or `EXTRACT` (31); `EquipmentSlot` has no 32–43; there is no `ItemUseToItem`.

### Risks (rule 3) and bugs of the original
- **Distance to the alchemist on every request** and window closed on warp, death and logout: in the original,
  once opened, you can refine anywhere.
- **Validate every cell of the grid:** window 5, right range, stone not equipped, no repeats
  (count distinct items). In the original an equipped stone can be consumed and cells 212–223
  of the stone inventory get confused with those of equipment (always test window and cell).
- Charge the fee only after knowing the new item was created.
- Rate limit on `/dragon_soul` (the original accepts it even with the player dead).
- The stones' bonuses go through the engine of #0 (recompute, not add and subtract).

### Data
`item_proto` (the stones type 29 in ranges, the Mythic rows, items 100000–100500, 30270),
`dragon_soul_table.txt` (tables of types, bonuses, weights, refining, extraction), the alchemist's
quests. In Ulthar's `item_proto.txt` the 30 Mythic rows have two more columns than the
header; our server reads the client's binary `item_proto`, so it has to be confirmed that the Mythic
vnums are there.

### Estimate and owner
**L** (inventory, decks, activation, time, bonuses) + **M** (refining, recharge, extraction). Owner:
`gameplay-engineer`.

## 5. Offline shops and shop search

### For the player
The shop stays open after the player leaves the game, with a deadline; the money from sales goes to the
item box (#11). With a magnifier, you search what is for sale and buy from a distance.

### What the client already does and expects

**Creating the shop** — CG **55 (0x37)** `TPacketCGMyShop`, 36 bytes + N × 17:

| Offset | Type | Size | Field |
|---|---|---|---|
| 0 | u8 | 1 | header 0x37 |
| 1 | char[33] | 33 | shop name |
| 34 | u8 | 1 | number of items N |
| 35 | u8 | 1 | id of the cost table (`shop_cost`), not days |

Each item `TShopItemTable` (17 bytes with won):

| Offset | Type | Size | Field |
|---|---|---|---|
| 0 | u32 | 4 | vnum (the server ignores it) |
| 4 | u8 | 1 | amount (ignored) |
| 5 | u8 | 1 | item window |
| 6 | u16 | 2 | item cell |
| 8 | u32 | 4 | price in yang |
| 12 | u32 | 4 | price in won |
| 16 | u8 | 1 | position in the shop's 5 × 8 grid |

**Shop** — GC 38 (0x26) `TPacketGCShop` already exists for NPC shops: header, size u16,
subheader. New subheaders with won: 12 "not enough won" and 13 "not enough yang and won". Each
shop item (`packet_shop_item`) is **47 bytes**: vnum u32, price u32, won u32, amount u8,
position u8, 3 sockets i32, 7 bonuses of 3 bytes. The sign above the NPC is GC 39 (0x27), 38 bytes
(header, VID, name char[33]). Management (open, edit prices, take items out, collect) is all through
chat commands (`/shop_open`, `/update_shop_item ...`, `/close_shop`, `/shop_cheque`, and the
server answers with `shop_add`, `shop_item`, `shop_cost`, etc. as chat commands).

**Search:**

| Packet | Header | Struct | Size |
|---|---|---|---|
| CG search | 216 (0xD8) | `TPacketCGPrivateShopSearch` | 64 |
| CG close | 217 (0xD9) | `TPacketCGPrivateShopSearchClose` | 1 |
| CG buy | 218 (0xDA) | `TPacketCGPrivateShopSearchBuyItem` | 6: header, position u8, shop VID u32 |
| GC results | 216 (0xD8) | `TPacketGCPrivateShopSearch` | 3 (header, size u16) + N × 76 |
| GC open | 217 (0xD9) | `TPacketGCPrivateShopSearchOpen` | 1 |

Search request (64 bytes):

| Offset | Type | Field |
|---|---|---|
| 0 | u8 | header |
| 1 | u8 | class (0–3) |
| 2 | u8 | item type (0 = all) |
| 3 | i32 | subtype (−1 = all) |
| 7 / 11 | i32 / i32 | refine min / max |
| 15 / 19 | i32 / i32 | level min / max |
| 23 / 27 | i32 / i32 | yang min / max |
| 31 | char[25] | name (prefix, no capitals) |
| 56 / 60 | i32 / i32 | won min / max |

Each result: the 47 bytes of the item, the seller's name (char[25]) and the VID of the shop's NPC (u32).

### Rules of the original server
- The offline shop is an NPC 30000 with the owner's name, placed near where the owner opened it. Maximum
  40 items, 2 shops per player (configurable), cost and deadline from the `shop_cost` table, limit per
  map and channel from `shop_limit`, blocked on channel 99. It closes by itself when it sells the last item;
  on closing or expiring, the items left go to the item box.
- Yang from sales: goes to the item box as a "yang" row. Won: accumulates in the shop and is
  collected, or goes to the box on closing.
- Search: needs the magnifier (60004, 1 h, only marks the shop on the minimap on the same map) or the
  trade glass (60005, 7 days, buy from a distance). It only sees shops of the same core.

### What already exists in QuantumCore
NPC shop (`World/Shop.cs`, `Shop/` packets). There are no trades between players, private shops,
offline shops, search or gift. Phase 2 item 1 (trades and private shops) comes first.

### Risks (rule 3) and bugs of the original not to copy
The original has a long list; the ones that matter most:
1. Collecting the won of **any** shop by id alone (without checking the owner).
2. The validation of items on creation skips half the entries (you can put equipped, locked or
   non-tradable items on sale) and does not limit N to 40 (stuck items, cost charged).
3. Two entries with the same inventory cell → dupe on purchase.
4. Edit mode stored in the DB and never reset: if a core crashes midway, the owner takes the item out on another
   core while the shop keeps selling it (dupe between cores).
5. Prices without a cap (overflow to negative) and won without a limit on editing.
6. Search without checking the magnifier, without a result limit (the u16 size wraps around above 862
   results) and without rate limit; the buy from a distance does not confirm price or vnum (the owner can swap
   the item at the position and the buyer pays the new price).
7. SQL built with player text (names) and the tax applied to the buyer instead of the seller.

For us: a shop has **a single state owner** (the core where the NPC is), with a lock in Redis and
row version; the purchase carries the vnum and the price the buyer saw and fails if they changed; all
limits (40 items, price ≤ maximum yang, won ≤ maximum) validated on the server.

### Data
Our own new tables (`player_shop`, `player_shop_items`, `shop_cost`, `shop_limit`), `item_proto`
(magnifier and trade glass, NPC 30000), locale of the messages.

### Estimate and owner
Offline shops **L** (plus the gift, #11); search **M**. Owner: `gameplay-engineer`, with a mandatory review by the
`security-engineer` (items and money).

## 6. Won (cheque)

### For the player
A second currency for high values: in Ulthar, **1 won = 100,000,000 yang**. It is exchanged at the NPC and
used in shops and trades.

### What the client already does and expects
- Point **145** (`POINT_CHEQUE`) in `CharacterPoints` and in `CharacterPointChange`.
- **`ItemDrop2` CG 20 (0x14): carries a won field (u32) between the yang and the amount**; the packet has
  13 bytes (plus the sequence). `ItemDrop` CG 12 (0x0C) the same, without the amount (12 bytes).
- Trades (CG 27 / GC 42): subheader to put won (CG 6, GC 8) and "not enough won" (GC 9).
- Shops: the won field in each item and subheaders 12 and 13 (see #5).
- Item 80020 "Won" (type 35): the won dropped on the ground.

### Rules of the original server
- Inconsistent maximum in the original: the code refuses from 1000, the messages say 999 and the exchange quest limits it to 100. **Proposal: maximum of 999.**
- Exchange at NPC 9005: won → yang from 1 to 19 at a time with no fee (as long as the yang does not go over 2,000,000,000); yang → won from 1 to 19 with a 3 % fee.
- Dropping won creates item 80020 with no owner (anyone picks it up), which disappears in 60 s.
- In a trade, if the receiver goes over the maximum, the won is lost (it is debited and not credited).

### What already exists in QuantumCore
`ShopItem` has the `Cheque` field. Missing are `EPoint.CHEQUE = 145`, the column on the player, the won field in
`ItemDrop` (see "Findings"), trades and the exchange NPC.

### Risks (rule 3)
- Debit and credit in the same operation, with the maximum checked **before** debiting.
- Yang and won as integers with overflow checks on all sums.
- Exchange on the server side (command or NPC), with no values from the client.

### Data
Exchange quest (NPC 9005), `item_proto` (80020).

### Estimate and owner
**M.** Owner: `gameplay-engineer`. Depends on trades (Phase 2 item 1) for the trade part.

## 7. Energy system

### For the player
Old items (level 35+) are handed to the alchemist in exchange for energy fragments; 30 fragments
make a crystal. Using the crystal gives, for 30 minutes, N % more of all equipment bonuses.

### What the client already does and expects
No new packets: `ItemUse`, `AffectAdd` with affect **531** and point **128** (`ENERGY`), and the
`CharacterPointChange` of point 128. Point 129 (end of energy) is computed by the client from the
affect; the server does not send it.

### Rules of the original server
- Quest at NPC 20001: item of level ≥ 35 → 0 to 15 fragments 51001 (three tables by level).
- Crystal 51002: 30 fragments + 1000 yang, guaranteed the first time, 30 % afterwards. On creation, it draws
  the value (1, 3, 5, 7 or 10 %) and the duration (1800 s) from the data in `blend.txt`.
- Effect: v % more of each type of bonus, summed over the items equipped on body, head, feet, wrist,
  weapon, necklace, earring and shield, rounded down; it follows equipping and unequipping.
- It does not stack: it refuses if the same affect is already there.

### What already exists in QuantumCore
`EApplyType.ENERGY = 82` and the affect packets. Missing are point 128, the item type `BLEND` (27), the
loading of `blend.txt`, affect 531 and the "bonus on bonus" in the engine of #0.

### Risks (rule 3) and bugs of the original
- **In the original the bonus doubles** after any recomputation of points (applied twice) and
  +v % is left over when the affect ends. With the engine of #0 (full recomputation) it does not happen.
- Limit the socket value to the values in `blend.txt` (a forged item cannot give 200 %).
- The quest refuses items that are equipped, locked or in a trade.

### Data
`blend.txt`, energy quest, `item_proto` (51001, 51002).

### Estimate and owner
**M.** Owner: `gameplay-engineer`.

## 8. Old pet

### For the player
An item summons an animal that follows the player and, while summoned, gives the item's bonuses.

### What the client already does and expects
Nothing of its own: the pet is a normal mob (`SpawnCharacter` with the mob's vnum, `CharacterInfo` with the
name, movement and removal).

### Rules of the original server
- Quest items (in Ulthar, 53001–53017, 38200/38201) and a quest that links item → mob and toggles
  summon/unsummon. One pet at a time.
- The pet follows with the same distances as the mount. It gives the applies and bonuses **of the item** while it is
  summoned (some only in a dungeon); it disappears if the item leaves the inventory.

### What already exists in QuantumCore
Mob spawn and simple quests. There are no followers.

### Risks (rule 3)
The item → mob map stays on the server. Check on each tick that the item is still in the owner's inventory
(in the original there is a window of ~400 ms after swapping the item). The bonuses go through the engine of #0.

### Data
Pet quest, `item_proto` (pet items), `mob_proto` (pet mobs).

### Estimate and owner
**M** (shares the "follower" with the mount of #3). Owner: `gameplay-engineer`.

## 9. Target info and target HP

### For the player
On selecting a monster, the HP is seen with numbers and the list of what it may drop. On selecting
a player, the HP is also seen.

### What the client already does and expects

`SetTarget` GC 63 (0x3F) `TPacketGCTarget`, **14 bytes** (already exists):

| Offset | Type | Size | Field |
|---|---|---|---|
| 0 | u8 | 1 | header 0x3F |
| 1 | u32 | 4 | target VID (0 clears) |
| 5 | u8 | 1 | HP % |
| 6 | i32 | 4 | current HP |
| 10 | i32 | 4 | maximum HP |

`TargetInfoLoad` CG 59 (0x3B) `TPacketCGTargetInfoLoad`, 5 bytes (header, VID u32) + sequence (already
exists, empty handler).

`TargetInfo` GC **58 (0x3A)** `TPacketGCTargetInfo`, **14 bytes**, one packet **per item** of the list:

| Offset | Type | Size | Field |
|---|---|---|---|
| 0 | u8 | 1 | header 0x3A |
| 1 | u32 | 4 | target VID |
| 5 | u32 | 4 | race (mob vnum) |
| 9 | u32 | 4 | item vnum |
| 13 | u8 | 1 | amount |

`SpawnCharacter` already carries the level and the AI flag (mob info).

### Rules of the original server
- Players' HP visible (except polymorphed ones, who show as the mob); horses with the owner's horse
  HP. The HP is resent to everyone who has the target selected on each change.
- Target info: only for monsters and metins; the list comes from the same drop tables used when
  killing, computed for the player who asks.

### What already exists in QuantumCore
`SetTarget` with decimal HP, sending HP for players and resending to those who have the target
(`TargetedBy`), level and AI on spawn. Missing are GC 0x3A and the `TargetInfoLoad` handler.

### Risks (rule 3)
- **In the original, a nonexistent VID brings the server down** (it does not check the target) and the 3 s
  limit is commented out. Check that the VID exists, is a monster or metin and is in view of the player; one
  answer per target every 3 s.
- Do not reveal drops of hidden events (only the normal tables).

### Data
The drop tables we already load (`mob_drop_item`, `common_drop_item`, `etc_drop_item`).

### Estimate and owner
**S.** Owner: `gameplay-engineer`.

## 10. Shining

It is **client only**: the client reads a table of its own (vnum → up to 3 effects) and attaches the effects to the
model when the body or weapon part changes. The server has nothing; it only has to send the right vnums
in the parts (that of the costume, if there is one), which comes with #3. Task: the `client-engineer` confirms that
the table is in the client's pack and that the items the server sends show up with shining.
**S** (verification). Owner: `client-engineer`.

## 11. Gift system (item box)

### For the player
A box where the yang and won from sales arrive, and the items of closed shops. The player opens it and collects one item or everything.

### What the client already does and expects
No binary packets, only chat commands:

| Direction | Command | Fields |
|---|---|---|
| server → client | `gift_info N` | number of pages |
| server → client | `gift_clear` | — |
| server → client | `gift_item id vnum qty pos date from reason sockets bonuses` | cell in a 15 × 8 grid; sockets `a\|b\|c`; bonuses `t,v\|…` |
| server → client | `gift_load` | end of the page |
| client → server | `/gift_refresh [page]` | — |
| client → server | `/gift_get <id>` or `/gift_get all` | — |

### Rules of the original server
Table `player_gift` (owner, vnum — 1 = yang, 80020 = won —, amount, reason, origin, state
waiting/delivered, dates, sockets, bonuses). It refreshes every 5 minutes per player. Collecting: it refuses if it
goes over the maximum yang or won, or if there is no space in the inventory.

### What already exists in QuantumCore
Nothing. There are `SendChatCommand` and the `[Command]` commands, which are enough for the protocol.

### Risks (rule 3)
- **In the original the collection is not atomic** (it marks as delivered without checking that it was still
  waiting): two cores can deliver the same row. For us: mark `delivered` only if it was
  waiting and belongs to the player, in a transaction, and only deliver if it affected 1 row.
- Parameters in the SQL (the original concatenates names).
- Order: the item enters the inventory and the write queue in the same step in which the row changes
  state (write-behind, ADR-003).
- Instead of 5 minutes per player, warn the owner when a new row is created.

### Estimate and owner
**M.** Owner: `persistence-engineer`.

## Findings made in passing (current bugs, outside these systems)

1. **`ItemDrop` (CG 0x14) without the won field.** The client sends header, position (3), yang (4), won (4),
   amount (1); ours reads without the won. With this client, dropping an item can desync the
   connection. Small fix, with a byte test (S2-16).
2. **`ShopNotEnoughMoney` and `ShopNoSpaceLeft` (GC 0x26) with the wrong layout.** The client always reads
   header, size u16 and subheader (4 bytes); ours put the subheader before the size (and
   `NoSpaceLeft` does not even have a size) (S2-17).
3. The price of `ShopItem` is already in S0-02 (4 bytes in the original).

## E2E scenarios (for the `qa-automation`)

| System | Scenario |
|---|---|
| 0 | An item with 2 bonuses is dropped, picked up, saved and read back: the bonuses and sockets are kept; equipping it changes the points in `CharacterPoints`; taking it off restores them |
| 1 | Bot with a weapon of "Força contra Relâmpago 20" hits an `ATT_ELEC` mob: damage 20 % above the bot without the bonus (same seed); fire mob against a bot with 50 % fire resistance: −15 % |
| 2 | Bot opens the window, combines two grade 1 sashes with the seed that gives success: receives grade 2 with 5 %, loses 100,000 yang; absorbs a weapon: the weapon disappears, the sash keeps its vnum and the points go up by the formula; ADD of an equipped item is refused |
| 3 | Body costume worn: the neighbors receive part 0 with the costume's vnum; weapon costume with a different subtype is refused; mount worn appears as a follower and `/ride` sends the `MountVnum` |
| 4 | Stone equipped in deck 0, `/dragon_soul a 0`: affect 541 and bonus; 60 s later socket 0 went down 60; grade refining with 2 different stones returns "invalid material" |
| 5 | Offline shop with 2 items; the owner leaves; another bot buys 1: the yang appears in the owner's box when they come back; creating with 41 items is refused |
| 6 | Exchange of 1 won: yang −103,000,000, won +1; drop 1 won and another bot picks it up |
| 7 | 5 % crystal: the equipment bonuses go up 5 % and go back to the value after 1800 s; a recomputation midway does not double them |
| 8 | Pet item used: the follower mob appears and the points go up; the item is dropped and the pet disappears |
| 9 | `TargetInfoLoad` of a mob: N packets 0x3A arrive with the drops; nonexistent VID: nothing and the connection continues |
| 11 | Two collections of the same gift at the same time (two cores): only one delivers |
