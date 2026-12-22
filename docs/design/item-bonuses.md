# Random item bonus tables (bonuses 1–5 and 6–7)

Owner: `game-designer` (with the `gameplay-engineer`). Date: 20 Dec 2026. Phase 2: add and switch bonuses.

We do not have the original server's `item_attr` or `item_attr_rare`: in the original they come from DB
tables and we have no dump. These tables are **our own design**. The values stay close to the classic and
were taken from public sources (below) and from the analysis in `game-loop-and-balance.md`. We did not
copy any file or dump.

**Data files** (in the format `ItemAttributeTables` already reads, F2-17):

- `docs/design/data/item_attr.txt`: bonuses 1 to 5, with 45 lines.
- `docs/design/data/item_attr_rare.txt`: bonuses 6 and 7, with 21 lines.

To use them, copy the two files to the server's data folder (`item_attr.txt` and
`item_attr_rare.txt`).

Each line has these columns:

- `apply`: the name of the `EApplyType`.
- `weight`: the relative probability of the bonus.
- `lv1`–`lv5`: the value at each level.
- The maximum level for each item type, in this order: `weapon body wrist foots neck head shield
  ear`. 0 means the bonus is never drawn for that type.

## How the tables are used (rules already in the server)

The following points describe the current code (`ItemBonuses`). They are not new decisions.

- **Add (bonuses 1–5):**
  - The chance of success depends on how many bonuses the item already has: 100/80/60/50/30 %.
  - The level is drawn with 40/50/10/0/0 % for levels 1 to 5.
  - The bonus is drawn by weight among those that can be drawn for that item type. One the item
    already has is never drawn, including those from the proto.
  - The level drawn is capped at the maximum of that item type's column.
- **Switch (bonuses 1–5):** all bonuses are drawn again. The level is drawn with 0/10/40/35/15 %, or with
  0/10/50/39/1 % with item 76014.
- **Rare (bonuses 6–7):**
  - The draw is uniform. The weight is ignored, so it is set to 1.
  - The bonus is always drawn at the maximum level of the item type, so the item type's column picks
    the value. Example: rare Max HP gives 500 on armor and 200 on the other pieces.

## Bonuses 1–5

Legend of the item type columns: Weapon, Body (armor), Wrist (bracelet), Foots (shoes),
Neck (necklace), Head (helmet), Shield, Ear (earrings). 5 means the bonus is drawn up to
level 5 on that item type and — means it is not drawn.

| Bonus (`EApplyType`) | Weight | Lv. 1–5 | Where it is drawn |
|---|---|---|---|
| Strong against animals, orcs, mystics, undead and devils (`ATTACK_BONUS_ANIMAL`/`ORC`/`MILGYO`/`UNDEAD`/`DEVIL`) | 10 each | 2/4/6/10/20 % | Weapon, Wrist, Head, Shield, Ear |
| Strong against half-humans (`ATTACK_BONUS_HUMAN`) | 4 | 1/2/3/5/6 % | Weapon, Wrist, Head, Shield, Ear |
| Attack value (`ATT_GRADE_BONUS`) | 6 | 5/10/15/30/50 | Body |
| Cast speed (`CAST_SPEED`) | 6 | 2/4/6/10/20 % | Weapon, Body |
| Attack speed (`ATTACK_SPEED`) | 4 | 1/2/3/5/8 % | Foots, Head |
| Movement speed (`MOV_SPEED`) | 6 | 2/4/6/10/20 % | Ear |
| Critical hit (`CRITICAL_PCT`) | 3 | 1/2/3/5/10 % | Weapon, Foots, Neck |
| Piercing hit (`PENETRATE_PCT`) | 3 | 1/2/3/5/10 % | Weapon, Wrist |
| Poison, stun and slow (`POISON_PCT`, `STUN_PCT`, `SLOW_PCT`) | 8, 6, 6 | 1/2/3/5/8 % | Poison: Weapon, Head. Stun: Weapon, Foots, Neck. Slow: Weapon, Foots |
| Poison resistance (`POISON_REDUCE`) | 8 | 1/2/3/4/5 % | Ear |
| Defense against stun and slow (`IMMUNE_STUN`, `IMMUNE_SLOW`) | 3 each | 1 (level 1) | Shield |
| STR, DEX, INT and VIT (`STR`, `DEX`, `INT`, `CON`) | 8 each | 2/4/6/8/12 | Weapon, Shield |
| Max HP (`MAX_HP`) | 5 | 500/1000/1500/2000 (max level 4) | Body, Wrist, Foots, Neck |
| Max SP (`MAX_SP`) | 8 | 10/20/30/50/80 | Body, Wrist, Foots, Neck |
| HP and SP regeneration (`HP_REGEN`, `SP_REGEN`) | 8 each | 4/8/12/20/30 % | Neck, Head |
| Damage absorbed as HP (`STEAL_HP`) | 4 | 1/2/3/5/10 % | Body, Wrist |
| Damage absorbed as SP (`STEAL_SP`) | 6 | 1/2/3/5/10 % | Body, Neck, Head |
| Steal SP (`MANA_BURN_PCT`) | 6 | 1/2/3/5/10 % | Wrist, Ear |
| Defense against sword, two-handed, dagger, bell, fan and arrow (`RESIST_SWORD`/`TWO_HAND`/`DAGGER`/`BELL`/`FAN`/`BOW`) | 8 each | 2/4/6/10/15 % | Body, Foots, Neck, Ear |
| Resistance to fire, lightning and wind (`RESIST_FIRE`/`ELEC`/`WIND`) | 8 each | 2/4/6/10/15 % | Body, Wrist, Head |
| Magic resistance (`RESIST_MAGIC`) | 4 | 2/4/6/10/15 % | Body, Wrist, Head |
| Dodge arrows (`DODGE`) | 6 | 2/4/6/10/15 % | Foots, Head |
| Block hits (`BLOCK`) | 5 | 2/4/6/10/15 % | Shield |
| Reflect melee hits (`REFLECT_MELEE`) | 5 | 1/2/3/6/10 % | Body, Shield |
| EXP and yang double bonus (`EXP_DOUBLE_BONUS`, `GOLD_DOUBLE_BONUS`) | 6 each | 2/4/6/8/20 % | Foots, Neck, Shield |
| Double items (`ITEM_DROP_BONUS`) | 6 | 2/4/6/8/20 % | Wrist, Ear |

## Bonuses 6–7 (rare)

The "Value per item type" column gives the value the bonus has on each piece, because the rare one is always drawn
at the maximum level of that piece.

| Bonus | Lv. 1–5 | Value per item type |
|---|---|---|
| Attack value (`ATT_GRADE_BONUS`) | 5/10/20/35/50 | 50 on the weapon, 20 on the other pieces |
| Max HP (`MAX_HP`) | 50/100/200/350/500 | 500 on armor, 200 on the other pieces |
| Max SP (`MAX_SP`) | 5/10/20/40/80 | 80 on the necklace, 20 on the other pieces |
| Poison and poison resistance (`POISON_PCT`, `POISON_REDUCE`) | 1/2/3/4/5 % | 5 % on all pieces |
| Damage absorbed as SP (`STEAL_SP`) | 1/1/2/2/3 % | 3 % on all pieces |
| Damage absorbed as HP (`STEAL_HP`) | 1/1/2/2/3 % | 3 %, only on shoes |
| Strong against monsters (`ATTACK_BONUS_MONSTER`) | 2/4/6/8/10 % | 10 %, only on the weapon |
| Strong against metin stones (`ATTACK_BONUS_STONE`) | 3/4/5/6/8 % | 8 %, on the weapon and the necklace |
| Strong against bosses (`ATTACK_BONUS_BOSS`) | 1/2/3/4/5 % | 5 %, only on the necklace |
| Strength of lightning, fire, ice, wind, earth and dark (`ATTACK_BONUS_ELEC`…`DARK`) | 2/4/6/8/10 % | 10 %, only on the weapon |
| Resistance to magic, ice, earth and dark (`RESIST_MAGIC`, `RESIST_ICE`/`EARTH`/`DARK`) | 1/2/3/5/8 % | 8 %, only on armor |
| Fall resistance (`IMMUNE_FALL`) | 1 | Only on armor |

## Balance decisions

1. **Maximum level 99 and a 20 % cap on the sash (owner's decisions, 2026-12-20).**
   - The levels in the tables are bonus levels, not character levels, so the cap of 99 does not change
     the values.
   - The sash absorbs at most 20 % of the bonuses of the weapon or the armor. Examples: 10 % critical
     becomes 2 % and 2000 HP becomes 400. No absorbed bonus reaches half of level 5 of
     a piece.
2. **Critical and piercing are seldom drawn (weight 3).**
   - Added up, the items reach 30 % critical (weapon, necklace and shoes at level 5) and 20 % piercing.
   - Level 5 is rare: 1 % on the switch with 76014 and 15 % on the normal switch. A set with 30 %
     critical costs a lot.
   - The soft cap on normal hits (BAL-06, section 4.4) holds the peak.
3. **Bonus against half-humans at 6 % at most per piece and with a low weight (4).**
   - Added up over the five pieces where it can be drawn, it gives 30 % at most. There is no rare one against humans.
   - The summed cap of 30 % against class and human (section 4.4) **does not exist in the code yet**: the
     `CalculateAttackBonus` does not cap any point. Until then, the table holds the total.
   - Future work (BAL-15 in the backlog): apply the 30 % cap when the point is read and then
     raise the maximum to the classic (1/2/3/5/10 %).
4. **No bonus against class (`ATTACK_BONUS_WARRIOR`…) or class resistances in 1–5 or in the
   rare ones.**
   - In the classic they came from specific items and not from the draw.
   - Putting them in the draw would decide PvP by equipment (section 4.3, point 5).
5. **Elements.**
   - The strength against elements and the resistances to ice, earth and dark are only drawn in the rare ones.
   - The resistances to fire, lightning and wind are in bonuses 1–5, as in the classic.
   - All of this only counts against monsters (F2-03), not in PvP.
   - On the weapon, the six elements are 6 of the 14 possible rare ones. This is on purpose: the weapon is the PvE piece.
6. **Contained rares.** Outside each rare's main piece, the value stays at about half or
   less of level 5 of bonuses 1–5, so as not to compete with the bonus switch or with the sash. The
   exceptions are on purpose:
   - 50 attack on the weapon, which does not have that bonus in 1–5;
   - 500 HP on armor;
   - 80 SP on the necklace.
7. **Left out** are the bonuses that do not exist in our `EApplyType`:
   - claw (lycan) and bleeding;
   - "resistance to half-humans";
   - "block piercing";
   - "bonus 1–5 +";
   - bonuses of specific skills.

   The "% of the total" values of the recent rare ones became fixed values.

## Sources

- Official Metin2 wiki (Gameforge), page "Bonuses", consulted on 20 Dec 2026:
  <https://en-wiki.metin2.gameforge.com/index.php/Bonuses>. From it come the values per level, the item types
  of each bonus 1–5 and the ranges of bonuses 6/7. The wiki describes the current official server. The recent
  bonuses (claw, bleeding, zodiac, etc.) were left out.
- Values we changed relative to the wiki:
  - `BLOCK` at level 4 and 5: the wiki gives 6 % and 8 %; we use 10 % and 15 %, because the wiki itself
    lists 15 % in the sequence.
  - `MAX_HP`: the wiki does not give level 5, so the maximum level is 4.
  - `ATTACK_BONUS_HUMAN` at level 5: the wiki gives 10 %; we use 6 % until there is the 30 % cap (decision 3).
- The weights and the rare values per item type are ours. They come from the analysis in
  `docs/design/game-loop-and-balance.md` (sections 4.3 and 4.4) and from the probabilities of
  adding and switching that are already in the code.
