# Game loop and balance

Author: `balance-designer`, 20 Dec 2026. State: study for a decision (not a spec yet).

Basis of comparison: the original server that ships with the Ulthar SF v2 client (data in
`quantum-core-x-recursos`, read-only), against the `main` of our server on 20 Dec 2026.
The numbers come from `tools/analysis/balance_original.py`, which reads the original data from
an external path and only prints aggregates. No table of the original goes into the repo (rule 9). The
formulas below are described in words.

```
python -I tools/analysis/balance_original.py --ulthar <recursos>/ulthar-sf-v2/extracted \
    --skilltable <client>/locale/common/skilltable.txt --kills-per-min 30 --aoe 5
```

## Summary

1. **The original XP curve is a wall after 80.** From 1 to 99 it is 19.6 billion XP, and
   65 % of that is between 90 and 99. With rates at ×1, the model gives about **2,650 h of dedicated
   play to 99** (about 4,500 h of casual play). There is also a content hole
   between 70 and 78. From 99 on, each level costs about 2.2 to 2.5 billion and there are no mobs
   above level 100: Ulthar's 120 is unreachable (more than 100,000 h).
2. **Our server does not have an economy yet.** Monsters do not give gold (`MinGold`/`MaxGold` are
   in the model but not used). Selling to an NPC pays 5.15 times more than in the original and ignores the
   stack amount. `GetMobItemRate` returns `100_000_000`, which overflows the `int` in the drop
   calculation. Before opening a beta, this has to be fixed.
3. **The original's drop data comes empty.** In the extracted package, `common_drop_item`,
   `etc_drop_item` and `drop_item_group` have 0 bytes. Spirit stones only drop from metins of
   level 25 to 70 (60 % per metin), and books and upp have no source in the files. The drop table
   has to be designed by us, which serves rule 9 and the goal of having content of our own.
4. **In PvP, the original is more balanced than people say, but by chance.** At level 75, with G1
   and equal +7 equipment, the average time to kill is between 5 and 15 s and the average DPS between 690
   (healing shaman) and 1,180 (body warrior). The real imbalances come from the rules: magic and bow
   skills ignore defense, penetration adds the victim's defense to the damage, critical
   has no cap on normal hits, and bonuses against classes and the sash multiply everything. In our
   combat there are three divergences from the original (see section 4.3).
5. **Decisions accepted by the owner (2026-12-20):** "Sim, aceito nível 99 e teto de 20% na sash".
   - **Maximum level at launch: 99.**
   - **Sash: absorption cap of 20 % at launch**, applied on the server (rule 3, F2-04).

   - **Launch XP rate: ×2.5 from 1 to 69 and ×2 from 70 to 98** ("Sim, aceito a taxa de XP",
     2026-12-20): ~163 h to 75 and ~1,300 h of dedicated play to 99. It goes in the launch profile of
     `Game:Rates` (BAL-01); the code default stays ×1.

   **Recommendation:** gold and drops at ×1 until there is telemetry. Metrics of yang and item inflow and outflow
   by source from the first day of the beta.

The items proposed to the `producer` are in section 6 (BAL-01 to BAL-12).

---

## 1. Game loop

### 1.1 In the original (Ulthar SF v2)

| Scale | What the player does | What they gain | What brings them back |
|---|---|---|---|
| **1 h session** | Hunts on a map of their band (groups of 4 to 6 mobs with area skills), breaks metins, sells junk to the NPC, buys potions, raises skills with books | XP (1 to 10 million per hour between 30 and 90 in the dedicated model), 10,000 to 250,000 yang per hour, spirit stones, materials | The next level, the next +4 stone, a rare drop, the guild group |
| **Day** | 2 to 4 sessions: hunting, a dungeon (Demon Tower, caves), biologist, refining a piece, private shops, a duel or guild war | +7/+9 equipment, switched bonuses (enchanting), a skill grade (M → G), yang from sales | Timers (biologist, dungeons), events (OX, happy hour), the guild |
| **Weeks** | From 75 to 90: Exile caves; 90+: Dragon Cape and bay; sash, Dragon stones, kingdom war | Grade 4 sash, Dragon stones, titles, ranking | The 99, PvP (guild wars, arena), the economy of offline shops |

### 1.2 On our server today (`main`, 20 Dec 2026)

| Scale | What the player does | What they gain | What brings them back |
|---|---|---|---|
| **1 h session** | Hunts (normal hits and buff skills; attack skills still do not deal damage: `Damage` only accepts `NORMAL` and `NORMAL_RANGE`), picks up drops, sells to the NPC, buys potions | XP (with no cap per hit nor party sharing) and yang **only from NPC sales** (monsters do not give gold) | The level |
| **Day** | Party, guild, `/pvp` with acceptance | Nothing that accumulates beyond the level | Little: there are no chained quests (state in #72), refining, trades, dungeons or events |
| **Weeks** | Does not exist | — | — |

Our loop today is an XP treadmill without an economy and without a goal after the level. Phase 2 of the
ROADMAP (trades, refining, quests, dungeons) and the client systems (`client-systems.md`)
fill in the middle. This study gives the numbers so that filling it in does not inflate the economy nor
shorten progression.

### 1.3 Diagram

```mermaid
flowchart LR
  subgraph Sessao["Session (1 h)"]
    C[Hunt mobs and metins] --> D[XP + yang + drops]
    D --> V[Sell to NPC / private shop]
    V --> P[Buy potions and scrolls]
    P --> C
  end
  subgraph Dia["Day"]
    D --> R[Refine / enchant equipment]
    R --> DG[Dungeon / biologist / event]
    DG --> D
  end
  subgraph Semanas["Weeks"]
    R --> E[Final equipment: +9, sash, Dragon stones]
    E --> PVP[PvP: duels, guild, kingdoms, arena]
    PVP -->|ranking, prestige| E
    E -->|new level map| C
  end
```

The "Day" and "Weeks" boxes do not exist yet on our server. Each Phase 2 system
adds an arrow, and each arrow is a source or a sink that section 3 has to measure.

---

## 2. Progression

### 2.1 XP curve of the original

The table used by the English locale is the "common" one of 120 levels. The aggregates per band (XP to
pass all the levels of the band):

| Band | XP of the band | Cumulative XP | % of the total up to 99 |
|---|---:|---:|---:|
| 1–9 | 68,600 | 68,600 | 0.0 % |
| 10–19 | 1.48 M | 1.54 M | 0.0 % |
| 20–29 | 10.8 M | 12.3 M | 0.1 % |
| 30–39 | 39.9 M | 52.2 M | 0.2 % |
| 40–49 | 103 M | 155 M | 0.5 % |
| 50–59 | 224 M | 379 M | 1.1 % |
| 60–69 | 523 M | 902 M | 2.7 % |
| 70–79 | 1.47 B | 2.37 B | 7.5 % |
| 80–89 | 4.57 B | 6.94 B | 23.3 % |
| 90–98 | 12.65 B | **19.59 B** | 64.6 % |
| 99–104 | 13.25 B | 32.84 B | — |
| 105–109 | 11.84 B | 44.68 B | — |
| 110–114 | 12.15 B | 56.83 B | — |
| 115–119 | 12.39 B | 69.22 B | — |

(M = million, B = billion.)

The XP of each kill follows these rules of the original (in words):
- Mob XP × percentage by level difference. The table goes from 1 % (the mob is 15 or more
  levels below) to 180 % (15 or more above); it is worth 100 % at the same level and at the two levels
  immediately below. Bosses have a table of their own, harsher below the player's level.
- Premium, ring and event multipliers, and then the server rate (100 % by default).
- **Cap per kill:** at most 1/10 of the XP missing for the next level.
- Split among the attackers according to damage and by party (distribution table by level).
- Dying takes away a percentage of the level's XP (table per level).
- Status points: 1 for every quarter of the level, 3 per level, **only up to 90**.

### 2.2 Model of hours to 99

**Assumptions** (all are parameters of the script):
- The player is a reference warrior: ST = 6 + 2 per level up to 90, the best two-handed weapon
  or sword +5 available at their level in the `item_proto`, normal hit with the original formula (section
  4.1) against the defense of each mob, at 1.5 hits per second.
- Skills multiply the DPS of normal hits by 1.5. It is the ratio the PvP model gives the
  body warrior (1,176 / 817).
- The player hunts in groups of mobs with area skills (AoE factor) and spends 3 s per kill (walking,
  picking up). Kills per minute have a cap (the pace of spawn and pull).
- For each level, the model chooses the field map or open dungeon with the most XP per hour, only
  among the maps whose mob level average does not go over the player's level + 8. The spawns come from the
  original's regen files, with the groups resolved.
- Rates at ×1, no premium, no XP rings, no party and no deaths.

Two profiles:

| | Casual (cap of 10 kills/min, AoE ×2) | Dedicated (cap of 30 kills/min, AoE ×5) |
|---|---:|---:|
| To 30 | 31 h | 18 h |
| To 50 | 140 h | 89 h |
| To 75 | 586 h | 374 h |
| To 90 | 1,924 h | 1,162 h |
| **To 99** | **4,490 h** | **2,646 h** |
| To 105 | 10,225 h | 5,953 h |
| To 120 | > 240,000 h | > 139,000 h |

First version of this study: 4,650 h and 8,577 h to 99. The script was reading the regen types `g` and `r` the wrong way round; the review of PR #73 fixed that. In the original, `m` is a mob, `g`/`ga` a group from
`group.txt` (all members) and `r` a group of groups from `group_group.txt` (one group drawn; the
original draws it uniformly and ignores the weight, `mob_manager.cpp` ~297, which changes the sums by
about 1.3 %). Commented lines do not count. At levels 1 and 2 no map passes the level filter; there the
model uses the map with the lowest level average.

**Maps the model chooses:** b1/a1 (mobs of level ~12) up to ~25; a3 at 30; Seungryong valley at
40; spider cave 1 at 50; spider cave 2 (mobs of level ~64) from 60 to 77; Exile
caves 1 (~85) from 78 to 84 and caves 2 (~90) from 85 to 104; mist forest and Thunder Mountain from
105. **There is a content hole between 70 and 78:** spider 2 is below the player and
caves 1 are still 8 or more levels above. The 71–80 band takes 456 h, against 110 h at 61–70. It is
the right place for a new dungeon or map of level ~75 (to be passed to the `quest-designer` and the
`game-designer`). From 99 up, the mobs are below the player and the percentage drops with each
level (92 % at 105, 50 % at 110, 1 % from 115 on).

### 2.3 Comparison with the "old-school" we want

The ROADMAP asks for classic progression, but the target audience (Portuguese speakers, small community, competing
with private servers that sell themselves on quality of life) is not going to give 2,650 h to 99. I propose
these targets for the dedicated player (~4 h per day):

| Milestone | Target | Original ×1 (model) | With the decided rate (section 5.1) |
|---|---:|---:|---:|
| 30 (end of the tutorial and the first quests) | 5–10 h | 18 h | ~7 h |
| 75 (medium PvP, caves) | 150–200 h (~6 weeks) | 374 h | ~163 h |
| 90 (end of most of the content) | 450–550 h (~4 months) | 1,162 h | ~557 h |
| 99 (top, **maximum level decided**) | 1,200–1,300 h (~10 months) | 2,646 h | ~1,299 h |

In the casual profile, the proposal gives ~254 h to 75 and ~2,206 h to 99. Alternatives that the script
also computes (`--exp-rates`): ×2 on everything gives 187 h and 1,323 h; ×2.5 up to 79 and ×2 after gives
150 h and 1,256 h.

It is still old-school: 99 is rare and 90–99 is the longest phase, but it fits in a year of play.

---

## 3. Economy

### 3.1 Sources of yang

**Gold from monsters (original):** on each kill there is a probability that gold drops, which depends on the
mob's rank (20 % pawn, 25 % knight, 30 % strong knight, 50 % boss, 100 % king/metin) × the
level difference percentage (the same table as XP) × the server rate. The amount is
uniform between `GOLD_MIN` and `GOLD_MAX` of the `mob_proto`. There is a 1 % chance of 10 piles dropping, with the
full amount each (×10), and rare ×5/×10 (1/10,000 and 1/50,000). Bosses split the gold into 25 to
35 piles.

**Gold per hour** (dedicated model, ×1, hunting only; metins also give 100 to 5,000 per stone):

| Band | Yang/h (dedicated) | Yang/h (casual) |
|---|---:|---:|
| 1–10 | 25,000 | 15,000 |
| 11–20 | 20,000 | 11,000 |
| 21–30 | 48,000 | 29,000 |
| 31–40 | 72,000 | 48,000 |
| 41–50 | 93,000 | 58,000 |
| 51–60 | 141,000 | 83,000 |
| 61–70 | 160,000 | 102,000 |
| 71–80 | 135,000 | 84,000 |
| 81–90 | 215,000 | 123,000 |
| 91–99 | 180,000 | 104,000 |

Added up to 99, a player creates about **450 million yang** from hunting alone (~190 M to 90),
in both profiles: the profile changes the hours, but not the gold per kill. With the proposed XP rates, the
player spends fewer hours at each level and creates ~220 M to 99. The client's
yang limit is `u32` (4.29 billion): that is why Ulthar has the won (1 won = 100 M of
yang, F2-12).

**Sale to an NPC (original):** the proto's purchase price × the amount (or the amount divided by the
price, for items counted per unit), **÷ 5**, minus a **3 % fee**. A +0 weapon of 61–90 yields
~112,000 yang.

### 3.2 Sinks

| Sink | Original | Order of magnitude |
|---|---|---|
| Potions | NPC shops (the price is in the DB's `shop` table, not extracted). In the proto, the small/medium/large red costs 32/96/160 and the blue 96/288/480 | 200 to 400 potions per hour from 60: 30,000 to 60,000 yang/h, about 1/3 of the hunting gold |
| Refining +0 → +9 | Costs in `refine_proto` (DB, not extracted). Blessing scroll at 5,000 in the proto, pearls at 12,000–24,000 | The biggest mid-game sink; to be measured when we have the data (BAL-08) |
| Sash | Combination at 100,000 / 200,000 / 300,000 / 500,000 per attempt, charged even when it fails | **First grade 4 sash: ~16 grade 1 sashes and ~2.4 M yang. 20 % sash (decided cap): ~139 grade 1 sashes and ~24 M yang; a 25 % one would cost ~230 and ~40 M** (expected-value model with the spec's rates) |
| Skill books | Generic book at 1,000 in the proto; the real cost is time (a delay of 18 to 30 h between readings) | Small in yang |
| Private / offline shops | Shop cost (`shop_cost`) and the won fee (3 %) | Small; useful as a transaction fee |
| Repair | Does not exist in Metin2 (no durability) | — |
| Guild | Investment of guild XP and yang | Medium, only at the end of the game |

**Inflation risk in the original:** in the mid-game hunting gives 140,000 to 215,000 yang per hour and
potions take ~1/3. Without expensive refining or sash, more than 100,000 yang per hour per active
player is left over. With 200 players active 3 h per day, that is ~60 M of new yang per day in the economy. In
private servers, the sinks that hold this are refining (+7 → +9) and the sash. If those
systems come in late, prices in private shops go up in a few weeks.

### 3.3 Item drops (stones, books and upp)

**Original formula, in words:** on each kill a "delta" is calculated (the percentage by
level difference; boss table for bosses that are not metins), with rares +500 and +1000, × the
item rate. Each drop entry passes if `percentage in the file × 10,000 × delta / 100` is
greater than or equal to a random number from 1 to 4,000,000. With delta 100, **1 % in the file gives 1/400 per
kill** (0.25 %). The "kill" groups give an item every N kills on average. The metins' spirit stones:
`stone percentage × delta × 400` against the same 4,000,000, that is, the stone's percentage is the direct
probability with delta 100.

**What is in the Ulthar v2 data:**

| Source | Content |
|---|---|
| `common_drop_item`, `etc_drop_item`, `drop_item_group` | **Empty (0 bytes)** |
| `mob_drop_item` | A single group (an event boss) |
| Spirit stones of the metins | Metins from 25 to 70: **60 % per metin**. The grade distribution rises with the metin's level: at level 25, +0/+1/+2 at 30 % each, +3 at 9 % and +4 at 1 %; at level 70, 0 % of +0, 26 % of +1, 41 % of +2, 30 % of +3 and 3 % of +4. Metins from 5 to 20 and from 75 to 105 give no stone |
| Skill books, blessing scrolls, pearls and refining materials | **No source in the files** (maybe in quests or the DB) |

The drop table has to be designed by us (BAL-09). Targets in section 5.2.

### 3.4 What our server already implements and what is missing

The review of PR #73 confirmed the seven bugs of this section and of 4.3 (item rate and overflow,
empty `Delta`, `ATTACK_BONUS`, hit rate, critical of hits, NPC sale and mob gold). The
fix goes in a separate PR; items BAL-01 to BAL-06 keep the rest (configuration and decisions).

| Piece | State in `main` |
|---|---|
| Gold from monsters | **Does not exist.** `MonsterData.MinGold`/`MaxGold` are loaded and never used |
| Sale to NPC | `Shop.SellAsync` pays `proto.SellPrice` (the shop price column) once per stack: **5.15 times the original** on single items (+0 weapon of 61–90: 576,000 against 112,000) and **amount ignored** on stacks (200 potions are worth one) |
| Purchase from NPC | `BuyPrice × count` or the shop price: correct |
| Drop formula | The same as the original in structure (`DropProvider`), but `PlayerEntity.GetMobItemRate()` returns **100,000,000** without premium (and 100 with premium, the wrong way round). `delta × 100,000,000` overflows the `int`: with delta 100 it gives ~14 M (always passes); with delta 85 it gives a negative number (never passes). The `Game:Drops:Delta` tables come empty by default and no configuration in the repo defines them: `MinMax(0, x, -1)` gives −1 and every mob kill throws `ArgumentOutOfRangeException` in `CalculateDrops` |
| Metin stones | Implemented like the original; `MetinStones`/`SpiritStones` empty by default |
| Server rates (XP, gold, items) | Do not exist (`// todo: implement server rates`) |
| XP table | `exp.csv` outside the repo; the maximum level is the number of rows |
| XP % by level difference | `ExperienceConstants` uses **the boss table** for all mobs (from −5 to −15 it gives less than the original for normal mobs, for example 30 % instead of 50 % at −10) |
| XP cap per kill (1/10 of the level) | Does not exist |
| XP sharing (damage, party) | Does not exist: the last attacker takes everything |
| Status points | 3 per level **without the cap at 90** |
| Refining, sash, trades, private shops | Do not exist (Phase 2, F2-04, F2-10) |

---

## 4. Combat and PvP

### 4.1 Formulas of the original (in words)

**Base attack (ATT_GRADE):** 2 × level + the class's stat bonus. The warrior and the sura add 2 × ST,
the ninja (4 × ST + 2 × DX) / 3 and the shaman (4 × ST + 2 × IQ) / 3. Mounted, the stat bonus never falls
below 2 × ST and the attack goes up with the horse's level. The ATT_GRADE bonuses (affects,
sash) are added.

**Defense (DEF_GRADE):** level + HT / 1.25 + sum of the armors (body, helmet, boots and shield: base
value + 2 × refine) + bonuses. **Magic defense:** level + (3 × IQ + HT) / 3 + half of the armor.

**Hit rate (AR):** the attacker's is (min(90, (4 × DX + 2 × level) / 6) + 210) / 300, from 0.7 to
1.0. The victim's is min(90, (4 × DX + 2 × level) / 6), used as (2·E + 5) / (E + 95) × 0.3. **Bug in the
original: the level used in the victim's part is the attacker's.** AR = the attacker's minus the victim's.

**Normal hit:** weapon damage = random between the weapon's min and max, × 2. Attack =
(ATT_GRADE + weapon damage − 2 × level) × AR + 2 × level + 2 × the weapon's refine bonus. Then:
× (100 + ATT_BONUS + magic/melee bonus %) / 100, race/element/class bonus (against mobs
there is an "else" chain, see `client-systems.md` §1), the victim's resistance to the attacker's
class, and −DEF_GRADE × (100 + DEF_BONUS) / 100. Below 3 it becomes a value from 1 to 5.

**Skills:** each skill's formula uses `atk` (the normal hit against the victim **without** the defense),
`mwep` (the weapon's magic attack + the refine), `ar`, the stats, `lv` and `k` = the power of the skill's
level / 100. Then:
- **Melee:** − weapon resistance, **− DEF_GRADE**.
- **Bow:** − bow resistance, **no defense**.
- **Magic:** race/class bonus, − RESIST_MAGIC, **no defense**.
- Finally × (100 + SKILL_DAMAGE_BONUS) % × (100 − SKILL_DEFEND_BONUS, max 99) %; on normal hits the
  equivalent pair is NORMAL_HIT_DAMAGE / NORMAL_HIT_DEFEND.

**Critical:** damage × 2. On **skills** the percentage goes through a soft cap (below 10 it is
halved; from 10 up, 5 + (x − 10) / 4: 50 gives 15 %). On **normal hits** the raw percentage is used.
In both cases the victim's critical resistance is subtracted.

**Penetration:** adds the victim's defense to the damage (DEF_GRADE × (100 + DEF_BONUS) / 100), that is, it cancels
the defense. Soft cap equal to the critical's on skills and raw percentage on normal hits;
the victim's resistance passive (skill) and penetration resistance are subtracted.

**Others:** block (normal melee hits only) and dodge (normal ranged hits only) in
%; melee reflect; Hosin (resistance to normal hits); mana shield (1/3 of the damage to
SP); capped item shop bonuses (+300 attack and −200 damage at most).

**Elements (F2-03):** only against NPCs. The player's element bonus counts against `ATT_x` mobs, and the
player's resistance is worth 0.3 % per point against mobs of that element. **In PvP nothing applies.**
**Sash (F2-04):** gives a percentage (1 % to 25 %) of the attack or defense and of the bonuses of the
absorbed item. **It applies in PvP in full.**

### 4.2 Comparison of the 8 builds

**Assumptions:** both players at the same level; the best +7 weapon of the class and the best +7 body
armor in the `item_proto` up to that level; no accessories, no item bonuses, no critical or
penetration. Stats add up what the level gives (for example, the body warrior at ST 90, DX 45,
HT 85). Own buffs only the flat attack and defense ones (Sword Aura, Strong Body, Enchanted
Blade, Enchanted Armor, Dark Protection, Attack+). Each attack skill is used whenever the
cooldown allows, with 1 s of cast; the rest of the time it is normal hits (1.5 per second, 3
with daggers). Control (stun, slow, poison), movement and party buffs are left out. HP with the draw per level at the
average (40).

**Level 75, skills at G1 (k = 0.82):**

| Build | HP | DEF | ATT | Average DPS | Hits only | Average time to die |
|---|---:|---:|---:|---:|---:|---:|
| Body warrior | 6,960 | 275 | 670 | **1,176** | 817 | 7.5 s |
| Mental warrior | 7,560 | **507** | 330 | 887 | 381 | **11.5 s** |
| Dagger ninja | 5,810 | 251 | 316 | 993 | 749 | **6.5 s** |
| Archer ninja | 6,810 | 271 | 283 | 1,021 | 685 | 7.8 s |
| Weapon sura | 6,210 | 325 | 576 | 958 | 588 | 6.8 s |
| Dark magic sura | 7,210 | 328 | 200 | 853 | 253 | 7.9 s |
| Dragon shaman | 7,060 | 275 | 236 | 734 | 189 | 7.4 s |
| Healing shaman | 7,060 | 275 | 268 | **690** | 304 | 7.4 s |

Time to kill, in seconds (the row attacks the column):

| | W. body | W. mental | N. dagger | N. bow | S. weapon | S. DM | Sh. dragon | Sh. heal |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Body warrior | 5.7 | 8.1 | 5.0 | 6.0 | 5.1 | 5.9 | 5.6 | 5.6 |
| Mental warrior | 7.4 | 11.9 | 6.4 | 7.7 | 6.8 | 8.0 | 7.4 | 7.4 |
| Dagger ninja | 6.4 | 14.9 | 5.3 | 6.6 | 6.2 | 7.3 | 6.3 | 6.3 |
| Archer ninja | 6.6 | 9.3 | 5.7 | 6.8 | 5.9 | 6.9 | 6.5 | 6.5 |
| Weapon sura | 7.0 | 10.3 | 6.0 | 7.3 | 6.3 | 7.3 | 6.9 | 6.9 |
| Dark magic sura | 7.9 | 10.7 | 6.8 | 8.2 | 7.1 | 8.3 | 7.8 | 7.8 |
| Dragon shaman | 9.2 | 12.1 | 8.1 | 9.8 | 8.2 | 9.6 | 9.0 | 9.0 |
| Healing shaman | 9.6 | 14.9 | 8.4 | 10.2 | 8.7 | 10.1 | 9.4 | 9.4 |

**Level 99, skills at P (k = 1.25):** the range tightens. DPS from 1,124 (healing shaman) to 1,608 (weapon
sura); time to die from 4.8 s (dagger ninja) to 8.2 s (mental warrior).

**What can be read:**
- Without item bonuses, the classes stay within ±25 % of the average DPS. The shaman is support (party
  buffs are not in the model), and the mental warrior is the tank (+55 % time to die).
- The mages (dark magic sura, shamans) barely depend on hits. Since their skills ignore
  defense, **+9 armor does not stop them**: only magic resistance and bonuses against classes.
- The dagger ninja against the mental warrior (14.9 s) is the worst matchup: Strong Body's defense
  takes away almost all the damage of the fast hits.
- The time to kill (5 to 15 s) is already short. With 30 % bonus against class, 20 % critical on
  hits and a 19 % sash, it drops to 2 to 6 s, and PvP becomes about who hits first.

### 4.3 Known imbalances of the original and divergences of our server

**In the original (not to be copied without deciding):**
1. Magic and bow skills ignore defense (in the original, the defense subtraction is commented out
   in those two cases). Mages scale with IQ and the weapon, and defense does not stop them.
2. The hit rate uses the attacker's level in the victim's part: the victim's level does not count.
3. Critical and penetration without a cap on normal hits and with a cap on skills. Items with 20 % or more
   critical give more to the hit builds (dagger ninja, body warrior).
4. Penetration adds the victim's defense: the more tank, the more penetration hurts. On a tank
   with 500 defense, 20 % penetration is worth +100 average damage per hit.
5. Bonus against class and resistance to class stack without a cap (against human, against warrior,
   resistance to warrior). PvP is decided by equipment.
6. Stun and slow without diminishing returns: control chains of the DM sura and the
   healing shaman.
7. Sash and Dragon stones: the sash at 25 % gives a quarter of a second weapon with the bonuses. It is the biggest
   power jump of the end game.

**In our `main` (to align or decide now):**
- **Critical on normal hits with the skills' cap** (`Entity.Damage`): a player with 30 %
  critical gets 10 % instead of 30 %. As `Damage` only handles normal hits, the cap is never the right one.
- **`ATTACK_BONUS` in integer division:** `attack *= (int)((100 + bonus) / 100)` ignores any bonus
  below 100 % (30 % attack does nothing) and doubles the attack when it reaches 100 %.
- **Hit rate with the victim's level:** it is more "correct" than the original, but it is not the same.
  I propose following the original and recording the decision in the test (section 5.3).
- Already in the backlog: `ATTACK_GRADE` the same for all jobs (S1-39); empty `CalculateAttackBonus`
  (F2-03); attack skills without damage (`NotImplementedException` in `Damage`).

### 4.4 What we want for "demanding PvP"

Measurable targets (in the script's simulator and, later, in the fidelity tests):
- **Time to kill 1v1 with "server" equipment (+9, average bonuses, 19 % sash): 6 to 12 s.**
  Never below 3 s, even with the best equipment: nobody dies without being able to react.
- **Average DPS of each build within ±15 % of the mean** with the same equipment, apart from the tank (mental:
  −30 % DPS, +40 % time to die) and the support (shamans: −20 % DPS and party buffs).
- **No skill takes more than 35 % of the HP of a victim of the same level** without a class bonus.
- Diminishing returns on control: the second stun within 10 s lasts half as long, the third
  fails.

To get there, when the systems are implemented:
- **Elements (F2-03):** keep out of PvP (as in the original and as the spec proposes). Elements
  are PvE progression, and PvP stays readable.
- **Sash (F2-04), decision accepted by the owner on 2026-12-20:** absorption cap of 20 % at launch
  (without the grade 4 upgrades from 20 % to 25 %). The server applies the cap on creation, on combination and
  when reading the absorption socket (rule 3: an item with more than 20 % coming from the DB or a bug is set
  to 20 %). A 25 % sash only if telemetry shows that the end game needs one more step.
  Absorbed bonuses count in PvP, but the absorbed bonus against class is limited to the same cap
  as items (below).
- **Bonus against class and against human:** summed cap of 30 % on attack and 30 % resistance to
  each class. The cap applies when the point is read, like S2-05's `GetLimitPoint`.
- **Critical and penetration:** soft cap also on normal hits (the same as skills). This is the
  only point where I deliberately depart from the original: it cuts the peak of the hit builds without
  touching skills.
- **Magic without defense:** keep (it is the game's 15-year balance), but give magic defense a role:
  −1 % magic damage per 10 magic defense above 100, with a cap of 30 %. Decision for the
  `game-designer`, sheet in BAL-06.

---

## 5. Recommendations

### 5.1 XP, gold and drop rates (old number → new and why)

| Rate | Original | Proposal | Reason |
|---|---|---|---|
| XP, levels 1–69 | ×1 | **×2.5: decision accepted by the owner on 2026-12-20** ("Sim, aceito a taxa de XP") | 75 in ~163 h (target 150–200 h); makes up for the content hole at 70–78 |
| XP, levels 70–98 | ×1 | **×2: decision accepted by the owner on 2026-12-20** | Puts 99 at ~1,299 h of dedicated play (target: under 1,300 h) |
| Maximum level | 120 (Ulthar) | **99 at launch: decision accepted by the owner on 2026-12-20** ("Sim, aceito nível 99 e teto de 20% na sash"); 105 only with new content | There are no mobs above 100; 99–120 costs 50 billion XP and has nowhere to be earned |
| Sash absorption | up to 25 % | **20 %: decision accepted by the owner on 2026-12-20**, applied on the server | Cuts the biggest PvP power jump (section 4.4) and lowers the cost from ~40 M to ~24 M yang |
| XP cap per kill | 1/10 of the level | **1/10 of the level** | Cuts "power leveling" on mobs far above, with no effect on normal hunting |
| Mob gold (probability and amount) | ×1 | **×1** | Old-school scarcity; only goes up with telemetry (weekly inflation < 3 %) |
| Sale to NPC | price ÷ 5 − 3 % | **same as the original** | It is today the only source on our server, and at 5× it inflates before sinks exist |
| Item drops | ×1 (no data) | **×1 over the new table** (5.2) | The new table is already designed for the intended pace |
| Metin stones | 60 % from 25 to 70 | **60 %, extended to the metins from 75 to 105** (grade +2 to +4) | High-level metins give nothing in Ulthar; they are the best place to put the end-game stone source |
| XP penalty on death | table per level | **same, and 0 in consented PvP** (`/pvp`, duel, arena) | Nobody should refuse a duel for fear of losing XP |

### 5.2 Drop targets per hour (for the new table, BAL-09)

Computed for the dedicated profile (~700 to 1,000 kills per hour up to 60, ~600 from 60 to 90). The
probability per kill is the target per hour divided by the kills per hour. In our formula, with
delta 100, an entry of x % in the file gives x/400 per kill.

| Item | Band | Target | Per kill (normal) | Bosses / metins |
|---|---|---|---|---|
| Skill book (of the class) | 20–60 | 1 every 2 h | ~1/1,800 | 1/40 on the map boss |
| Skill book | 60–90 | 1 every 1.5 h | ~1/1,000 | 1/25 |
| Soul stone (G → P) | 75+ | 1 every 25 h | ~1/17,500 | 1/200 on the dungeon boss |
| Blessing scroll | 30+ | 1 every 3 h | ~1/2,500 | 1/50 |
| Refining materials (mob parts) | per map | 4 to 6 per hour | ~1/180 | 3 per boss |
| Spirit stones | metins 25–105 | 1 every ~6 metins | — | 60 % per metin (the grade rises with the level) |

When implementing each system:
- **Refining (Phase 2 item 2):** the yang cost of +0 → +9 of a weapon of 75 should add up to ~8–12 h of
  hunting gold of the band (1.1 to 1.6 M at 135,000/h), plus the scrolls and the materials above. The
  +7 → +9 with a failure that destroys is the main mid-game sink.
- **Sash (F2-04):** keep the original's prices. The first grade 4 sash, from 12 % to 19 %, costs
  ~16 grade 1 sashes and ~2.4 M yang, about 11 h of gold of the 81–90 band. **With the decided 20 % cap**,
  the maximum sash costs ~139 grade 1 sashes and ~24 M yang (a 25 % one would cost ~230
  and ~40 M). The source of the grade 1 sashes (quest, boss drop or NPC) has to exist beforehand: without it
  the system does not start.
- **Private and offline shops (F2-10):** a 3 % fee on sales, destroyed (it goes to
  nobody). It is the only sink that grows with the economy.
- **Trades (Phase 2 item 1):** no fee, but with a log (audit).
- **Won (F2-12):** only after the money supply per active player passes 500 M (see the metrics).

### 5.3 Combat: what to align in the code now

1. Critical of normal hits with the raw percentage, as in the original (hit penetration is already
   raw in our code, `Entity.cs`; it only lacks the penetration resistance passive). Afterwards, if the
   `game-designer` accepts, the soft cap of section 4.4 with a switch
   (`Game:Combat:SoftCapNormalHits`).
2. `ATTACK_BONUS` and `MAGIC_ATTACK_BONUS` in real percentage (multiply and then divide).
3. The victim's hit rate with the attacker's level, as in the original, with a test and a comment
   explaining the choice.
4. XP: the normal mobs' table for normal ones and the boss table for bosses; the 1/10 cap.

### 5.4 Economy metrics (telemetry, linked to S0-06)

In the "QuantumCore:Game" `Meter`, which already exists (`GameServer.Meter`) and which S0-06's LoadTest already reads:

| Metric | Type | Tags | What for |
|---|---|---|---|
| `YangCreated` | Counter (long) | `source` = mob, npc_sell, quest, event, gm | Yang inflow |
| `YangDestroyed` | Counter (long) | `sink` = npc_buy, refine, sash, shop_tax, guild, death_drop | Yang outflow |
| `YangSupply` | ObservableGauge | — | Sum of the yang of online players (and a daily snapshot of all, from the DB, outside the tick) |
| `ItemsCreated` / `ItemsDestroyed` | Counter | `category` = stone, book, upp, equip, potion, sash; `source` / `sink` | Items by source and by sink |
| `ExpGained` | Counter | `band` = 1-29, 30-59, 60-89, 90-99; `source` = mob, quest | XP per band |
| `LevelReached` | Histogram (h of play) | `level` at milestones (30, 50, 75, 90, 99) | Real time to each milestone, against the targets of 2.3 |
| `Kills` | Counter | `map`, `rank` | Kills per hour and per map (validates the model) |
| `PvpFightDuration` | Histogram (s) | `attacker_job`, `victim_job` | Real time to kill, against the targets of 4.4 |

Rules: the counters are incremented on the tick (without allocating: tags from a fixed set, like pre-created
`TagList`s), and player names never go in the tags. The `devops-sre` alerts:
weekly inflation (`YangCreated − YangDestroyed`) / `YangSupply` > 5 %; a source with
more than 50 % of the yang created (sign of an exploit or a bot); a player with more than 1 % of the money
supply in a day (audit).

---

## 6. Items proposed for the `producer`

Provisional ids (BAL-xx). The `producer` assigns the final ones and the sprint.

| ID | Title | Owner | Est. | Acceptance criteria |
|---|---|---|---|---|
| BAL-01 | Configurable server rates (`Game:Rates`, in %, documented in `game.md`): XP **per level band** (list of pairs starting level → rate, for example `Exp: [{From: 1, Rate: 250}, {From: 70, Rate: 200}]`), `GoldDrop`, `GoldAmount` and `Item`. The code default is 100 (×1) for everything; the launch profile (the `Game`'s `appsettings`) carries the XP rate decided on 2026-12-20 (×2.5 from 1 to 69, ×2 from 70 to 98). It includes the fix of `GetMobItemRate` (100 without premium; sums in `long`, no overflow); `Game:Drops:Delta` tables with default values so as not to index −1 | gameplay-engineer | S | Tests: with delta 85 and 100 the drop probability is the formula's (no overflow); premium does not reduce the rate; without `Delta` configured the kill does not throw; without configuration the XP of a kill is the ×1 one; with the launch profile, a kill at level 69 gives ×2.5 and at 70 gives ×2 (the 1/10 level cap applies after the rate) |
| BAL-02 | Mob gold like the original: probability by rank × level difference × rate, amount between `GOLD_MIN` and `GOLD_MAX`, boss piles, 1 % of ×10; gold without an owner, as `AddGroundItem` already does. Depends on BAL-01 | gameplay-engineer | S | Tests by table (rank, level difference) with fixed random; 10,000 kills of a pawn of the same level give 20 % ± 1 % gold drops and the right average amount; E2E scenario: killing mobs drops yang that can be picked up |
| BAL-03 | Sale to NPC like the original: shop price × amount (or amount ÷ price for items counted per unit), ÷ 5, − 3 % | gameplay-engineer | S | Tests: selling a weapon of price 1,000 gives 194; selling a stack of 200 pays for the 200; the S1-42 path (DB failure) stays green |
| BAL-04 | XP like the original: normal vs boss table, cap of 1/10 of the level, status points only up to 90, XP penalty on death, 0 in consented PvP | gameplay-engineer | S | Tests by table: −10 levels gives 50 % on a normal mob and 30 % on a boss; a kill never gives more than 1/10 of the level; at level 91 there are no new points; dying in `/pvp` does not take XP |
| BAL-05 | XP split by damage and by party (party bonus by number of members and distribution by level), with the `game-designer`'s spec | gameplay-engineer (with game-designer) | M | Spec in the PR; tests: two attackers at 50/50 damage take half each; a party of 3 of the same level receives the spec's bonus; whoever is not near (outside the field of view) does not receive; E2E scenario with 2 bots in a party |
| BAL-06 | Combat aligned with the original: raw critical on normal hits (penetration is already raw; the penetration resistance passive is added), `ATTACK_BONUS` in real percentage, hit rate with the attacker's level (written decision); soft cap on hits and magic defense behind options (`Game:Combat`), off by default. Together with S1-39 | gameplay-engineer (with game-designer) | M | Tests by table with values computed by the original formula: 30 % critical gives 30 % on normal hits; +30 % attack raises damage 30 %; with the options on, the cap and the magic reduction give the values of section 4.4 |
| BAL-07 | Economy telemetry (table of section 5.4) in `GameServer.Meter`, without allocations on the tick, and inflation and concentration alerts | devops-sre (with gameplay-engineer) | M | The metrics show up in Prometheus/Aspire; a tick benchmark with the metrics does not regress more than 5 %; test: buying, selling and picking up gold moves the right counters; the alerts are documented |
| BAL-08 | Extract the missing Ulthar v2 data to the resources folder (outside the repo): `shop`, `shop_item`, `refine_proto` and `skill_proto` tables from the MySQL dump (part 002) and the server's drop files from the VM, if they are full there | persistence-engineer | S | Files in `quantum-core-x-recursos/ulthar-sf-v2/extracted/db/` with a note in the resources' `README`; nothing in the repo; the analysis script now reads `refine_proto` and `shop` and the study is updated with the refining and potion costs |
| BAL-09 | Own drop table (written by us, not copied): books, soul stone, scrolls, materials per map and metin stones from 75 to 105, with the targets of section 5.2, in the formats `DropProvider` reads. Depends on BAL-01 | balance-designer (with gameplay-engineer) | M | The files load without warnings; a simulation of 100,000 kills per band (script or test) stays within ±10 % of the targets per hour; no line copied from the original |
| BAL-10 | Server `exp.csv` for launch: 99 levels with the original's curve (the numbers are a game curve, but they are generated by a formula of ours that approximates it to ±2 % per band) and the rates of section 5.1 by configuration. Maximum level 99 and XP rate decided by the owner on 2026-12-20 (record in the ROADMAP) | balance-designer (with game-designer) | S | `exp.csv` with 99 rows generated by a script in `tools/analysis/`; the total per band stays within ±2 % of the table in section 2.1; with the rates, the model gives 75/90/99 within the targets of section 2.3 |
| BAL-11 | Sash cap in F2-04: maximum absorption of 20 % (owner's decision, 2026-12-20) applied **on the server** (rule 3): on creating grade 4, on combining (no upgrades above 20 %) and on loading the item (a socket with more than 20 % becomes 20 %, with a log warning). The value stays in configuration (`Game:Sash:MaxAbsorption`, 20 by default). It goes into the F2-04 criteria | gameplay-engineer (with game-designer) | S | Tests: the grade 4 created never goes over 20 %; combining a 20 % sash is refused without charging yang; an item with 25 % in the DB loads at 20 %; the client receives the capped value; sash E2E scenario with the combination stopping at 20 % |
| BAL-12 | Content hole at 70–78 (section 2.2): spiders 2 (mobs of level ~64) are below the player and the Exile caves 1 (~85) still 8 or more levels above; the 71–80 band takes 456 h against 110 h at 61–70. A map or dungeon around level 75 (mobs of 72 to 78), with a `game-designer` spec and `quest-designer` quests | game-designer (with quest-designer and balance-designer) | M | Spec with map or dungeon, mobs and levels; with the proposed spawns, the script's model gives the 71–80 band at most 1.5 times the hours of the 61–70 band (today 4.1 times) |

**Notes for the `game-designer`** (decisions of 2026-12-20, the owner's words: "Sim, aceito nível 99
e teto de 20% na sash"):
- Maximum level 99 at launch: the content and quests up to 99 are enough; the 70–78 hole (section
  2.2) asks for a map or dungeon of level ~75.
- Sash: the F2-04 spec (`client-systems.md`, §2) has to say that the maximum absorption is
  20 % and that the server applies the cap (not the client), as in BAL-11. The combination table at grade 4
  becomes "random between current + 1 and min(current + 5, 20)".
- Launch XP rate accepted by the owner on 2026-12-20 ("Sim, aceito a taxa de XP"): ×2.5 from 1 to
  69 and ×2 from 70 to 98, in the launch profile of `Game:Rates` (BAL-01).
- The 70–78 content hole is in BAL-12 (map or dungeon around level 75).

### Dependencies and order

```
BAL-01 ─┬─ BAL-02 ─┐
        ├─ BAL-03 ─┼─ BAL-07 (measure) ─ beta
        └─ BAL-09 ─┘
BAL-04 ─ BAL-05
BAL-06 (with S1-39) ─ F2-03 elements ─ F2-04 sash (with BAL-11)
BAL-08 ─ update of this study (refining, shops)
BAL-10 (before the closed beta)
BAL-12 (map or dungeon of ~75, before the open beta)
```

## Appendix: limits of this study

- The hunting model is of a single reference player (warrior) and always chooses the best map.
  In practice, parties hunt faster and casual players slower: the two profiles
  give the range. The `LevelReached` metric (5.4) replaces the model as soon as there are players.
- The PvP model has no item bonuses, critical, control, movement or party buffs. It serves
  to compare rules and classes among themselves, not to predict real duels.
- Refining costs and NPC shop prices: to be extracted (BAL-08).
- The skill formulas come from the client's skill table (read-only, evaluated by an evaluator
  with an allow list in the script). The server's `skill_proto` may have different cooldowns (see the note
  on Berserk in `docs/qa/ulthar-v2-validation.md`).
